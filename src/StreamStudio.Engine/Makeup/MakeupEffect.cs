using System.Globalization;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The video effect behind the makeup and touch-up filter: one shader that does every touch-up and every kind of
/// makeup, so dragging a slider only changes numbers and never recompiles anything.
/// </summary>
/// <remarks>
/// <para>
/// It runs inside libobs's effect language, which accepts a few things less than plain HLSL: constants are
/// <c>#define</c>s, a function can't take a <c>const</c> parameter, and a function must be written before the one that
/// calls it. A function's body is passed through as written, so everything inside one is ordinary Shader Model 4.
/// Loops and branches use <c>SampleLevel</c>, because there are no screen-space slopes inside them.
/// </para>
/// <para>
/// Each tracked face is four <c>float4</c> rows: how to turn a picture position into a spot on the face's mask
/// (two rows), where its mask lives in the shared mask pictures, and the face's usual skin colour.
/// </para>
/// </remarks>
internal static class MakeupEffect
{
    /// <summary>The most faces drawn at once.</summary>
    public const int FaceLimit = 4;

    /// <summary>How many <c>float4</c> rows each face takes.</summary>
    public const int FaceRows = 4;

    /// <summary>How many samples the skin blur takes around each pixel.</summary>
    public const int BlurTaps = 20;

    /// <summary>The size of the per-face array in <c>float4</c>s.</summary>
    public const int FaceRegisters = FaceLimit * FaceRows;

    /// <summary>The effect text libobs compiles.</summary>
    public static string Source { get; } = Header() + Body;

    /// <summary>The names the effect gives its settings, the picture size and the face rows.</summary>
    internal static string Header() =>
        MakeupUniforms.Defines()
        + string.Create(CultureInfo.InvariantCulture, $"#define FACE_REGISTERS {FaceRegisters}\n#define BLUR_TAPS {BlurTaps}\n");

    /// <summary>The shader itself, without the generated <c>#define</c> lines in front of it.</summary>
    internal const string Body = """
uniform float4x4 ViewProj;
uniform texture2d image;
uniform float4 look[LOOK_REGISTERS];
uniform float4 faces[FACE_REGISTERS];
uniform float4 frameInfo;
uniform float4 misc;
uniform texture2d maskA;
uniform texture2d maskB;
uniform texture2d maskC;
uniform texture2d maskD;
uniform texture2d maskE;
uniform texture2d maskF;
uniform texture2d occluder;

sampler_state textureSampler {
	Filter    = Linear;
	AddressU  = Clamp;
	AddressV  = Clamp;
};

struct VertInOut {
	float4 pos : POSITION;
	float2 uv  : TEXCOORD0;
};

VertInOut VSDefault(VertInOut vert_in)
{
	VertInOut vert_out;
	vert_out.pos = mul(float4(vert_in.pos.xyz, 1.0), ViewProj);
	vert_out.uv  = vert_in.uv;
	return vert_out;
}

float Luma(float3 c)
{
	return dot(c, float3(0.2126, 0.7152, 0.0722));
}

float3 ClipColour(float3 c)
{
	float l = Luma(c);
	float lo = min(min(c.r, c.g), c.b);
	float hi = max(max(c.r, c.g), c.b);
	if (lo < 0.0)
		c = l + (c - l) * l / max(l - lo, 0.00001);
	if (hi > 1.0)
		c = l + (c - l) * (1.0 - l) / max(hi - l, 0.00001);
	return c;
}

float3 WithLuma(float3 c, float l)
{
	return ClipColour(c + (l - Luma(c)));
}

float3 Screen(float3 under, float3 ink, float amount)
{
	return lerp(under, 1.0 - (1.0 - under) * (1.0 - ink), amount);
}

float3 Paint(float3 under, float3 ink, float amount, float depth)
{
	float3 tinted = WithLuma(ink, Luma(under));
	float3 shaded = under * ink;
	return lerp(under, lerp(tinted, shaded, depth), saturate(amount));
}

float Hash(float2 p)
{
	float3 p3 = frac(float3(p.x, p.y, p.x) * 0.1031);
	p3 += dot(p3, p3.yzx + 33.33);
	return frac((p3.x + p3.y) * p3.z);
}

void Blur(float2 uv, float2 px, float3 centre, float radius, float spread, out float3 soft, out float3 average)
{
	float spin = Hash(px) * 6.2831853;
	float inv = 0.5 / (spread * spread);
	float3 sumSoft = centre;
	float3 sumAverage = centre;
	float weightSoft = 1.0;
	float weightAverage = 1.0;
	[loop]
	for (int k = 0; k < BLUR_TAPS; k++)
	{
		float rho = sqrt((float(k) + 0.5) / float(BLUR_TAPS));
		float angle = float(k) * 2.3999632 + spin;
		float2 delta = float2(cos(angle), sin(angle)) * (rho * radius) * frameInfo.zw;
		float4 tap = image.SampleLevel(textureSampler, uv + delta, 0);
		float3 rgb = tap.rgb / max(tap.a, 0.002);
		float fall = (1.0 - 0.5 * rho) * tap.a;
		float3 away = rgb - centre;
		float close = exp(-dot(away, away) * inv);
		sumAverage += rgb * fall;
		weightAverage += fall;
		sumSoft += rgb * fall * close;
		weightSoft += fall * close;
	}
	soft = sumSoft / weightSoft;
	average = sumAverage / weightAverage;
}

float3 ApplyFace(float3 colour, float2 uv, float2 px, int index)
{
	float4 rowA = faces[index * 4];
	float4 rowB = faces[index * 4 + 1];
	float4 place = faces[index * 4 + 2];
	float4 skinMean = faces[index * 4 + 3];
	float2 cell = float2(rowA.x * px.x + rowA.y * px.y + rowA.z, rowB.x * px.x + rowB.y * px.y + rowB.z);
	if (rowA.w <= 0.001 || cell.x <= 0.0 || cell.x >= 1.0 || cell.y <= 0.0 || cell.y >= 1.0)
		return colour;

	float2 at = place.xy + cell * place.zw;
	float4 mA = maskA.SampleLevel(textureSampler, at, 0) * rowA.w;
	float4 mB = maskB.SampleLevel(textureSampler, at, 0) * rowA.w;
	float4 mC = maskC.SampleLevel(textureSampler, at, 0) * rowA.w;
	float4 mD = maskD.SampleLevel(textureSampler, at, 0) * rowA.w;
	float4 mE = maskE.SampleLevel(textureSampler, at, 0) * rowA.w;
	float4 mF = maskF.SampleLevel(textureSampler, at, 0) * rowA.w;

	float scale = rowB.w;
	float3 original = colour;
	float3 meanColour = skinMean.rgb;
	float meanLuma = skinMean.w;
	float3 off = colour - meanColour;
	// Skin work, blush, contour and highlight all stay off anything far from this face's skin colour, such as hair.
	float gate = 1.0 - smoothstep(0.28, 0.55, sqrt(dot(off, off)));
	float skin = mA.x * gate;
	float lips = mA.y;
	float whites = mA.z;
	float teeth = mA.w;
	float blush = mB.x * gate;
	float contour = mB.y * gate;
	float highlight = mB.z * gate;
	float underEye = mB.w;
	float lid = mC.x;
	float crease = mC.y;
	float liner = mC.z;
	float lashes = mC.w;
	float brows = mD.x;
	float lipLine = mD.y;
	float eyeZone = mD.z;
	float lipGloss = mD.w;
	float browSide = mE.x * gate;
	float innerCorner = mE.y;
	float outerCorner = mE.z;
	float lipFull = mE.w;
	float lowerLashes = mF.x;
	float waterline = mF.y;

	// One blur serves smoothing, skin tone, glow, shine, under-eyes and eye sharpening.
	float3 soft = colour;
	float3 average = colour;
	float wanted = L_smoothing_amount + L_tone_amount + L_glow_amount + L_shine_amount + L_underEyes_smooth + L_eyes_sharpen;
	float reach = max(max(skin, underEye), eyeZone);
	if (wanted > 0.001 && reach > 0.01)
	{
		float radius = max(scale * (0.006 + 0.012 * L_smoothing_amount + 0.008 * L_tone_amount), 1.5);
		float spread = 0.08 + 0.12 * L_smoothing_amount;
		Blur(uv, px, colour, radius, spread, soft, average);
	}

	float soften = saturate(L_smoothing_amount * 1.5) * skin;
	colour = lerp(colour, soft + (colour - soft) * L_smoothing_texture, soften);
	colour = lerp(colour, WithLuma(average, Luma(colour)), L_tone_amount * skin * 0.8);
	colour = Screen(colour, soft, L_glow_amount * skin * 0.6);

	float hot = saturate((Luma(colour) - meanLuma - 0.1) * 5.0);
	float3 calm = lerp(average, meanColour, 0.5);
	colour = lerp(colour, calm + (colour - average) * 0.25, hot * L_shine_amount * skin);

	float warm = L_warmth_amount;
	colour = lerp(colour, colour * float3(1.0 + 0.07 * warm, 1.0 + 0.01 * warm, 1.0 - 0.09 * warm), skin);

	float ease = saturate(L_underEyes_smooth * 1.4) * underEye;
	colour = lerp(colour, soft + (colour - soft) * 0.4, ease);
	float lift = saturate(L_underEyes_brighten * 1.6) * underEye;
	float reachLuma = max(Luma(colour), meanLuma + 0.03);
	colour = lerp(colour, WithLuma(lerp(colour, meanColour, 0.3), reachLuma), lift);

	float lum = Luma(colour);
	float3 whiter = lerp(colour, float3(lum, lum, lum), 0.65);
	whiter = whiter + (1.0 - whiter) * 0.35;
	colour = lerp(colour, whiter, saturate(L_eyes_brighten * 1.4) * whites);
	colour += (original - average) * (L_eyes_sharpen * eyeZone * 1.6);

	lum = Luma(colour);
	float chroma = max(max(colour.r, colour.g), colour.b) - min(min(colour.r, colour.g), colour.b);
	float toothLike = saturate((lum - 0.3) * 4.0) * (1.0 - saturate((chroma - 0.25) * 6.0));
	float3 bright = lerp(colour, float3(lum, lum, lum), 0.7);
	bright = bright + (1.0 - bright) * 0.25;
	colour = lerp(colour, bright, saturate(L_teeth_whiten * 1.4) * teeth * toothLike);
	colour = saturate(colour);

	// Makeup goes on top of the touched-up skin.
	// Deeper skin takes blush like a see-through wash, and a near-white highlight in its own warm tone, so neither goes chalky.
	// A highlight colour that was picked on purpose is left as chosen.
	float deep = saturate((0.62 - meanLuma) * 3.5);
	float tint = max(max(L_highlight_color.r, L_highlight_color.g), L_highlight_color.b) - min(min(L_highlight_color.r, L_highlight_color.g), L_highlight_color.b);
	float3 sheen = lerp(L_highlight_color, meanColour + (1.0 - meanColour) * 0.45, deep * 0.8 * (1.0 - saturate(tint * 3.0)));
	// Foundation evens the skin colour toward its own but keeps nearly all of each pixel's lightness, so it never turns deep or pale skin ashy.
	float3 base = WithLuma(L_foundation_color, lerp(Luma(colour), Luma(L_foundation_color), 0.12));
	// Makeup shapes ease in and out at their edges, so they melt into the skin instead of ending in a visible rim.
	blush = smoothstep(0.0, 1.0, blush);
	contour = smoothstep(0.0, 1.0, contour);
	highlight = smoothstep(0.0, 1.0, highlight);
	lid = smoothstep(0.0, 1.0, lid);
	crease = smoothstep(0.0, 1.0, crease);
	innerCorner = smoothstep(0.0, 1.0, innerCorner);
	outerCorner = smoothstep(0.0, 1.0, outerCorner);

	colour = lerp(colour, base, saturate(L_foundation_coverage * skin));
	// Shading is mixed a little toward this face's own skin, darkened, so contour and blush read as shadow and flush
	// in the skin's own tone rather than as a separate colour laid on top.
	float3 shadeInk = lerp(L_contour_color, meanColour * 0.62, 0.3);
	float3 flushInk = lerp(L_blush_color, WithLuma(meanColour * float3(1.12, 0.92, 0.9), Luma(L_blush_color)), 0.2);
	// Blush and contour share the cheek, so the contour gives way where the blush is strongest.
	float shading = contour * (1.0 - 0.5 * blush);
	colour = Paint(colour, shadeInk, L_contour_opacity * shading, 0.7);
	colour = Paint(colour, flushInk, L_blush_opacity * blush, 0.2 + 0.3 * deep);
	colour = Screen(colour, sheen, L_highlight_opacity * highlight * 0.9);
	colour = Paint(colour, L_browSides_color, L_browSides_opacity * browSide, 0.5);

	float shadow = L_eyeshadow_opacity;
	colour = Paint(colour, L_eyeshadow_color, shadow * lid, 0.5);
	colour = Paint(colour, L_eyeshadow_color2, shadow * crease * 0.9, 0.55);
	colour = Paint(colour, L_eyeshadow_innerColor, L_eyeshadow_innerAmount * innerCorner, 0.5);
	colour = Paint(colour, L_eyeshadow_cornerColor, L_eyeshadow_cornerAmount * outerCorner, 0.55);
	float speck = Hash(floor(cell * 160.0));
	float twinkle = 0.5 + 0.5 * sin(misc.y * 2.0 + speck * 40.0);
	float glitter = step(0.93, speck) * twinkle;
	colour += (L_eyeshadow_color * 0.18 + glitter * 0.55) * (lid * L_eyeshadow_shimmer * shadow);

	// The masks are soft at their edges, so thin shapes never reach full strength; a boost makes liner and lashes solid inside.
	colour = lerp(colour, L_waterline_color, saturate(L_waterline_opacity * saturate(waterline * 1.5)));
	colour = lerp(colour, L_eyeliner_color, saturate(L_eyeliner_opacity * saturate(liner * 1.8)));
	colour = lerp(colour, L_lashes_color, saturate(L_lashes_opacity * saturate(lashes * 2.0)));
	colour = lerp(colour, L_lowerLashes_color, saturate(L_lowerLashes_opacity * saturate(lowerLashes * 2.0)));
	colour = Paint(colour, L_brows_color, L_brows_opacity * brows, 0.5);

	int finish = (int)(L_lips_finish + 0.5);
	float depth = 0.5;
	float glossy = 0.0;
	float3 ink = L_lips_color;
	if (finish == 1)
	{
		depth = 0.4;
		glossy = 0.35;
	}
	else if (finish == 2)
	{
		depth = 0.35;
		glossy = 1.0;
	}
	else if (finish == 3)
	{
		depth = 0.3;
		glossy = 0.6;
		ink = lerp(ink, WithLuma(ink, Luma(ink) + 0.25), 0.6);
	}
	float worn = L_lips_opacity * (lips + lipFull * L_lips_fullness);
	float lipPower = saturate(L_lips_opacity * 2.0);
	colour = Paint(colour, ink, worn, depth);
	colour = Paint(colour, L_lips_linerColor, L_lips_liner * lipLine * lipPower, 0.6);
	colour += saturate((Luma(original) - 0.45) * 2.0) * 0.1 * worn * (1.0 - glossy);
	if (finish == 3)
		colour += glitter * 0.4 * worn;
	float shine = saturate(lipGloss * L_lips_gloss * glossy * lipPower);
	colour = lerp(colour, colour + (1.0 - colour) * 0.7, shine);

	// Whatever is in front of the face (a hand, a mug) keeps its own colour.
	float hidden = occluder.SampleLevel(textureSampler, uv, 0).r;
	return lerp(saturate(colour), original, saturate(hidden));
}

float4 PSDraw(VertInOut vert_in) : TARGET
{
	float4 source = image.Sample(textureSampler, vert_in.uv);
	int count = (int)misc.x;
	if (count <= 0 || source.a < 0.002)
		return source;

	float3 colour = source.rgb / source.a;
	float2 px = vert_in.uv * frameInfo.xy;
	[loop]
	for (int i = 0; i < count; i++)
		colour = ApplyFace(colour, vert_in.uv, px, i);
	return float4(saturate(colour) * source.a, source.a);
}

float4 PSCapture(VertInOut vert_in) : TARGET
{
	float2 delta = float2(0.25 / misc.z, 0.25 / misc.w);
	float4 sum = image.Sample(textureSampler, vert_in.uv + float2(-delta.x, -delta.y))
		+ image.Sample(textureSampler, vert_in.uv + float2(delta.x, -delta.y))
		+ image.Sample(textureSampler, vert_in.uv + float2(-delta.x, delta.y))
		+ image.Sample(textureSampler, vert_in.uv + float2(delta.x, delta.y));
	return float4(sum.rgb / max(sum.a, 0.002), 1.0);
}

float4 PSHold(VertInOut vert_in) : TARGET
{
	return image.Sample(textureSampler, vert_in.uv);
}

technique Draw
{
	pass
	{
		vertex_shader = VSDefault(vert_in);
		pixel_shader  = PSDraw(vert_in);
	}
}

technique Hold
{
	pass
	{
		vertex_shader = VSDefault(vert_in);
		pixel_shader  = PSHold(vert_in);
	}
}

technique Capture
{
	pass
	{
		vertex_shader = VSDefault(vert_in);
		pixel_shader  = PSCapture(vert_in);
	}
}
""";
}
