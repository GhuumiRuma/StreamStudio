using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The makeup effect compiles as the Shader Model 4 code libobs hands Direct3D 11, and uses every setting. This
/// stands the effect language's few differences in for libobs (it isn't loaded here); the real thing is checked by
/// the integration test that runs the engine.
/// </summary>
public sealed unsafe partial class MakeupShaderTests
{
    private const uint OptimizationLevel3 = 1u << 15;

    [Theory]
    [InlineData("VSDefault", "vs_4_0")]
    [InlineData("PSDraw", "ps_4_0")]
    [InlineData("PSCapture", "ps_4_0")]
    public void The_effect_compiles_as_shader_model_4(string entry, string profile)
    {
        Assert.True(OperatingSystem.IsWindows());
        var problems = Compile(PlainHlsl(), entry, profile);
        Assert.True(problems is null, problems);
    }

    /// <summary>
    /// The settings that change the shape of the paint rather than how it looks. The face masks are drawn from
    /// them, so the shader never reads them (FaceMasksTests checks each one moves its mask).
    /// </summary>
    public static readonly string[] ShapeSettings =
    [
        "blush.size", "blush.lift", "eyeshadow.spread", "eyeliner.thickness", "eyeliner.wing", "eyeliner.wingAngle", "lashes.length", "lashes.style",
        "lowerLashes.length", "waterline.length", "brows.thickness", "highlight.softness",
    ];

    [Fact]
    public void Every_other_setting_is_used_by_the_shader()
    {
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                var used = Regex.IsMatch(MakeupEffect.Body, $@"\b{MakeupUniforms.NameOf(field)}\b");
                var shape = Array.IndexOf(ShapeSettings, $"{feature.Key}.{field.Key}") >= 0;
                Assert.True(
                    used != shape,
                    used
                        ? $"{feature.Key}.{field.Key} is read by the shader, so it isn't a shape setting."
                        : $"The shader never reads {feature.Key}.{field.Key}, so that slider would do nothing.");
            }
        }
    }

    [Fact]
    public void The_effect_names_the_uniforms_and_techniques_libobs_is_given()
    {
        var source = MakeupEffect.Source;
        foreach (var name in new[] { "uniform texture2d image;", "uniform float4 look[LOOK_REGISTERS];", "technique Draw", "technique Capture" })
        {
            Assert.Contains(name, source, StringComparison.Ordinal);
        }

        Assert.Contains($"#define FACE_REGISTERS {MakeupEffect.FaceLimit * MakeupEffect.FaceRows}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void The_effect_is_plain_ascii_and_avoids_what_libobs_cannot_read()
    {
        var source = MakeupEffect.Source;
        Assert.All(source, c => Assert.True(c < 128, $"Non-ASCII character {(int)c}."));
        Assert.DoesNotContain("static const", source, StringComparison.Ordinal);
        Assert.DoesNotContain("?", source, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(source, @"\d\.?\d*f\b"), "Write 1.0, not 1.0f.");
    }

    /// <summary>The effect with the effect language's own words swapped for plain HLSL, and the techniques left out.</summary>
    private static string PlainHlsl()
    {
        var text = MakeupEffect.Source;
        text = text[..text.IndexOf("technique Draw", StringComparison.Ordinal)];
        text = text.Replace("uniform texture2d ", "Texture2D ", StringComparison.Ordinal);
        text = text.Replace("sampler_state textureSampler", "SamplerState textureSampler", StringComparison.Ordinal);
        text = text.Replace("Filter    = Linear;", "Filter    = MIN_MAG_MIP_LINEAR;", StringComparison.Ordinal);
        text = Regex.Replace(text, @"\bPOSITION\b", "SV_Position");
        return Regex.Replace(text, @"\bTARGET\b", "SV_Target");
    }

    /// <summary>Null when it compiles, otherwise what the compiler said.</summary>
    private static string? Compile(string source, string entry, string profile)
    {
        var bytes = Encoding.ASCII.GetBytes(source);
        fixed (byte* data = bytes)
        {
            var hr = D3DCompile(data, (nuint)bytes.Length, "makeup.hlsl", 0, 0, entry, profile, OptimizationLevel3, 0, out var code, out var errors);
            var message = errors != 0 ? ReadBlob(errors) : string.Empty;
            Release(code);
            Release(errors);
            return hr >= 0 ? null : $"{entry} ({profile}) failed with 0x{hr:X8}:\n{message}";
        }
    }

    private static string ReadBlob(nint blob)
    {
        var table = *(nint**)blob;
        var pointer = ((delegate* unmanaged<nint, nint>)table[3])(blob);
        var size = ((delegate* unmanaged<nint, nuint>)table[4])(blob);
        return Encoding.UTF8.GetString((byte*)pointer, (int)size);
    }

    private static void Release(nint blob)
    {
        if (blob != 0)
        {
            ((delegate* unmanaged<nint, uint>)(*(nint**)blob)[2])(blob);
        }
    }

    [LibraryImport("d3dcompiler_47.dll", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int D3DCompile(
        byte* source, nuint sourceSize, string sourceName, nint defines, nint include, string entryPoint, string target, uint flags1, uint flags2, out nint code, out nint errors);
}
