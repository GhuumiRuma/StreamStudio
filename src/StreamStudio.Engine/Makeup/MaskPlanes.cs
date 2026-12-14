using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The parts of a face the video effect can work on. Each is one channel of one of four mask pictures, and a plane's
/// bit number is its channel number: the first four are the red, green, blue and alpha of the first picture, and so on.
/// The last picture has only two planes in it.
/// </summary>
[Flags]
internal enum MaskPlanes : uint
{
    None = 0,
    Skin = 1 << 0,
    Lips = 1 << 1,
    EyeWhites = 1 << 2,
    Teeth = 1 << 3,
    Blush = 1 << 4,
    Contour = 1 << 5,
    Highlight = 1 << 6,
    UnderEye = 1 << 7,
    Lid = 1 << 8,
    Crease = 1 << 9,
    Liner = 1 << 10,
    Lashes = 1 << 11,
    Brows = 1 << 12,
    LipLiner = 1 << 13,
    EyeZone = 1 << 14,
    LipGloss = 1 << 15,
    BrowSide = 1 << 16,
    InnerCorner = 1 << 17,
    OuterCorner = 1 << 18,
    LipFull = 1 << 19,
    LowerLashes = 1 << 20,
    Waterline = 1 << 21,
    All = (1 << 22) - 1,
}

internal static class MaskNeeds
{
    /// <summary>How many planes there are, and so how many channels the four mask pictures hold.</summary>
    public const int Count = 22;

    /// <summary>Which parts of the face a look needs, so only those are worked out.</summary>
    public static MaskPlanes For(FaceLook look)
    {
        if (look.IsNeutral)
        {
            return MaskPlanes.None;
        }

        var planes = MaskPlanes.None;
        foreach (var feature in FaceLookSchema.Features)
        {
            if (look.IsOn(feature))
            {
                planes |= For(feature.Key);
            }
        }

        return planes;
    }

    /// <summary>The planes one feature draws on.</summary>
    public static MaskPlanes For(string feature) => feature switch
    {
        "smoothing" or "tone" or "glow" or "shine" or "warmth" or "foundation" => MaskPlanes.Skin,
        "underEyes" => MaskPlanes.UnderEye,
        "eyes" => MaskPlanes.EyeWhites | MaskPlanes.EyeZone,
        "teeth" => MaskPlanes.Teeth,
        "blush" => MaskPlanes.Blush,
        "contour" => MaskPlanes.Contour,
        "highlight" => MaskPlanes.Highlight,
        "lips" => MaskPlanes.Lips | MaskPlanes.LipLiner | MaskPlanes.LipGloss | MaskPlanes.LipFull,
        "eyeshadow" => MaskPlanes.Lid | MaskPlanes.Crease | MaskPlanes.InnerCorner | MaskPlanes.OuterCorner,
        "browSides" => MaskPlanes.BrowSide,
        "eyeliner" => MaskPlanes.Liner,
        "lashes" => MaskPlanes.Lashes,
        "lowerLashes" => MaskPlanes.LowerLashes,
        "waterline" => MaskPlanes.Waterline,
        "brows" => MaskPlanes.Brows,
        _ => MaskPlanes.None,
    };

    /// <summary>Whether a plane is one that is cut to the skin, so the skin has to be worked out first.</summary>
    public static bool NeedsSkin(MaskPlanes planes) =>
        (planes & (MaskPlanes.Blush | MaskPlanes.Contour | MaskPlanes.Highlight | MaskPlanes.UnderEye | MaskPlanes.BrowSide)) != 0;

    /// <summary>
    /// Whether the colour of the skin has to be read from the picture. It does for the skin itself and for every plane
    /// cut to it, because the video effect uses that colour, and how light it is, to tell skin from hair and to suit
    /// the look to the skin. A stand-in colour could hide blush, contour and highlight on skin far from it.
    /// </summary>
    public static bool NeedsSkinColour(MaskPlanes planes) => (planes & MaskPlanes.Skin) != 0 || NeedsSkin(planes);
}

/// <summary>
/// The settings that change the outline of a shape rather than how it is coloured. They go into the mask, so a change
/// takes a moment to show, the way a face does when it moves.
/// </summary>
internal readonly record struct FaceShape(
    float BlushSize,
    float BlushLift,
    float ShadowSpread,
    float LinerThickness,
    float LinerWing,
    float LashLength,
    float BrowThickness,
    float HighlightSoftness,
    LashStyle LashStyle = LashStyle.Natural,
    float LowerLashLength = 0.4f,
    float WaterlineLength = 1f,
    float LinerWingAngle = 0.25f)
{
    public static FaceShape From(FaceLook look) => new(
        (float)look.Number("blush", "size"),
        (float)look.Number("blush", "lift"),
        (float)look.Number("eyeshadow", "spread"),
        (float)look.Number("eyeliner", "thickness"),
        (float)look.Number("eyeliner", "wing"),
        (float)look.Number("lashes", "length"),
        (float)look.Number("brows", "thickness"),
        (float)look.Number("highlight", "softness"),
        LashStyles.Parse(look.Text("lashes", "style")),
        (float)look.Number("lowerLashes", "length"),
        (float)look.Number("waterline", "length"),
        (float)look.Number("eyeliner", "wingAngle"));
}

/// <summary>The kinds of false lash you can buy, which each shape the upper lashes their own way.</summary>
internal enum LashStyle
{
    Natural,
    Wispy,
    Doll,
    CatEye,
    Volume,
}

internal static class LashStyles
{
    public static LashStyle Parse(string key) => key switch
    {
        "wispy" => LashStyle.Wispy,
        "doll" => LashStyle.Doll,
        "cat" => LashStyle.CatEye,
        "volume" => LashStyle.Volume,
        _ => LashStyle.Natural,
    };
}
