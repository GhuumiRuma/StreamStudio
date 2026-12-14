using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// What the filter needs from a saved look, worked out once when the look changes, so neither the graphics thread nor the
/// face thread has to read the look itself. It never changes after it is made, so both can hold the same one.
/// </summary>
internal sealed class MakeupSettings
{
    /// <summary>How calm the face tracking is when nothing says, 0 to 1.</summary>
    public const double DefaultSteadiness = MakeupFilterSettings.DefaultSteadiness;

    /// <summary>How many times a second the faces are looked at when nothing says.</summary>
    public const double DefaultRate = MakeupFilterSettings.DefaultRate;

    /// <summary>The fewest and most times a second the faces can be looked at.</summary>
    public const double SlowestRate = MakeupFilterSettings.SlowestRate;

    public const double FastestRate = MakeupFilterSettings.FastestRate;

    /// <summary>A look that changes nothing.</summary>
    public static MakeupSettings Neutral { get; } = new(new FaceLook(), DefaultSteadiness, DefaultRate);

    public MakeupSettings(FaceLook look, double steadiness, double rate, bool holdBack = MakeupFilterSettings.DefaultHoldBack)
    {
        var packed = new float[MakeupUniforms.Floats];
        MakeupUniforms.Pack(look, packed);
        Packed = packed;
        IsNeutral = look.IsNeutral;
        Needs = MaskNeeds.For(look);
        Shape = FaceShape.From(look);
        MainOnly = look.Who == FaceLookWho.Main;
        Steadiness = double.IsFinite(steadiness) ? (float)Math.Clamp(steadiness, 0, 1) : (float)DefaultSteadiness;

        // A rate that is missing reads as nothing, and nothing isn't "as slowly as it goes".
        Rate = double.IsFinite(rate) && rate > 0 ? Math.Clamp(rate, SlowestRate, FastestRate) : DefaultRate;
        HoldBack = holdBack;
    }

    /// <summary>True to show a camera's picture one picture late, with the look worked out from that very picture.</summary>
    public bool HoldBack { get; }

    /// <summary>The look as the video effect reads it. Don't change it: it is shared.</summary>
    public float[] Packed { get; }

    /// <summary>True when the look changes nothing, so the filter can step aside.</summary>
    public bool IsNeutral { get; }

    /// <summary>The parts of the face the look draws on.</summary>
    public MaskPlanes Needs { get; }

    /// <summary>The settings that change the outline of a shape, which go into the masks.</summary>
    public FaceShape Shape { get; }

    /// <summary>True to follow only the biggest face.</summary>
    public bool MainOnly { get; }

    /// <summary>How much to steady the face tracking while a face is still, 0 to 1.</summary>
    public float Steadiness { get; }

    /// <summary>How many times a second to look at the faces, while there are some.</summary>
    public double Rate { get; }

    /// <summary>Seconds between looks at the faces, while there are some.</summary>
    public double Interval => 1 / Rate;
}
