namespace StreamStudio.Engine.Contracts.FaceLooks;

/// <summary>
/// The makeup filter's own settings in the video engine: the video-filter kind, the names of its settings and what
/// they may be. The app writes them and the engine reads them, so both use these.
/// </summary>
public static class MakeupFilterSettings
{
    /// <summary>The kind of video filter the engine registers (listed by <c>GetSourceFilterKindList</c>).</summary>
    public const string Kind = "streamstudio_makeup";

    /// <summary>The look, as the <see cref="FaceLook"/> JSON text.</summary>
    public const string LookKey = "look";

    /// <summary>How calm the face tracking is while a face is still, 0 to 1.</summary>
    public const string SteadinessKey = "steadiness";

    /// <summary>How many times a second the faces are looked at.</summary>
    public const string RateKey = "rate";

    /// <summary>
    /// Whether a camera's picture is held back one picture, so it is shown with the look worked out from it and the makeup
    /// stays on the face however fast it moves. The microphones are held back by as long, so speech still matches.
    /// </summary>
    public const string HoldBackKey = "holdBack";

    public const double DefaultSteadiness = 0.5;
    public const double DefaultRate = 30;
    public const bool DefaultHoldBack = true;

    /// <summary>The fewest and most times a second the faces can be looked at.</summary>
    public const double SlowestRate = 4;

    public const double FastestRate = 30;
}
