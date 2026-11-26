using System.Globalization;

namespace StreamStudio.Core.Obs;

/// <summary>One audio source in the mixer.</summary>
public sealed record ObsAudioChannel(
    string Name,
    ObsSourceKind Kind,
    double VolumeDb,
    bool Muted,
    string MonitorType,
    bool IsMainMic,
    bool IsGlobal,
    bool Heard,
    bool? NoiseSuppression,
    bool? NoiseGate)
{
    public bool IsMicrophone => Kind == ObsSourceKind.Microphone;

    /// <summary>"Hear it in my headphones": OBS plays it to the monitoring device as well.</summary>
    public bool Monitoring => !string.IsNullOrEmpty(MonitorType) && !string.Equals(MonitorType, ObsAudioMath.MonitorNone, StringComparison.Ordinal);

    /// <summary>OBS's "Monitor Only": she hears it in her headphones, but it's left out of the stream.</summary>
    public bool OnlyInHeadphones => string.Equals(MonitorType, ObsAudioMath.MonitorOnly, StringComparison.Ordinal);
}

/// <summary>The mixer: every audio source viewers can hear (or could, in another scene).</summary>
public sealed record ObsAudioState(bool Connected, bool Loading, IReadOnlyList<ObsAudioChannel> Channels)
{
    public static ObsAudioState Disconnected { get; } = new(false, false, []);

    public ObsAudioChannel? MainMic => Channels.FirstOrDefault(c => c.IsMainMic);

    public ObsAudioChannel? Find(string? name) => name is null ? null : Channels.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}

/// <summary>A live level in dB (−∞ for silence): after the volume slider and mute, and before them.</summary>
public readonly record struct ObsAudioLevel(double PeakDb, double InputPeakDb);

/// <summary>Audio in OBS: volumes, mute, headphones, mic clean-up filters and live meters.</summary>
public interface IObsAudio
{
    ObsAudioState State { get; }

    /// <summary>Raised on a background thread.</summary>
    event EventHandler? StateChanged;

    /// <summary>Latest levels per source while someone watches them.</summary>
    IReadOnlyDictionary<string, ObsAudioLevel> Levels { get; }

    /// <summary>At most about 12 times a second, on a background thread.</summary>
    event EventHandler? LevelsChanged;

    /// <summary>Asks OBS for live levels (a high-volume event) while a mixer is on screen. Dispose to stop.</summary>
    IDisposable WatchLevels();

    Task SetVolumeDbAsync(string inputName, double volumeDb, CancellationToken cancellationToken = default);
    Task SetMutedAsync(string inputName, bool muted, CancellationToken cancellationToken = default);
    Task SetMonitoringAsync(string inputName, bool hearInHeadphones, CancellationToken cancellationToken = default);

    /// <summary>Sets exactly one of the monitor types: none, monitor only (headphones, not the stream), or monitor and output.</summary>
    Task SetMonitorTypeAsync(string inputName, string monitorType, CancellationToken cancellationToken = default);
    Task SetNoiseSuppressionAsync(string inputName, bool enabled, CancellationToken cancellationToken = default);
    Task SetNoiseGateAsync(string inputName, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Mutes or unmutes the main microphone. Returns the new state, or null when there's no microphone.</summary>
    Task<bool?> ToggleMicMuteAsync(CancellationToken cancellationToken = default);
}

/// <summary>OBS's mixer maths: the slider curve, dB conversions and meter colours.</summary>
public static class ObsAudioMath
{
    public const string MonitorNone = "OBS_MONITORING_TYPE_NONE";
    public const string MonitorAndOutput = "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT";
    public const string MonitorOnly = "OBS_MONITORING_TYPE_MONITOR_ONLY";
    public const string NoiseSuppressionKind = "noise_suppress_filter_v2";
    public const string NoiseGateKind = "noise_gate_filter";
    public const string NoiseSuppressionName = "Noise Suppression";
    public const string NoiseGateName = "Noise Gate";

    /// <summary>The quietest level the meters draw (anything below is shown as silence).</summary>
    public const double MeterFloorDb = -60;
    public const double MeterYellowDb = -20;
    public const double MeterRedDb = -9;

    /// <summary>The lowest volume the slider sets before "silent" (like OBS's fader).</summary>
    public const double SliderFloorDb = -96;

    private const double LogOffsetDb = 6.0;
    private const double LogRangeDb = 96.0;
    private const double LogOffsetVal = -0.77815125038364363;
    private const double LogRangeVal = -2.00860017176191756;

    /// <summary>Slider position (0 = silent … 1 = full volume) to dB, using OBS's own logarithmic fader curve.</summary>
    public static double SliderToDb(double position)
    {
        if (double.IsNaN(position) || position <= 0) return double.NegativeInfinity;
        if (position >= 1) return 0;
        return -(LogRangeDb + LogOffsetDb) * Math.Pow((LogRangeDb + LogOffsetDb) / LogOffsetDb, -position) + LogOffsetDb;
    }

    /// <summary>dB to slider position (0…1), the inverse of <see cref="SliderToDb"/>.</summary>
    public static double DbToSlider(double db)
    {
        if (double.IsNaN(db) || db <= -LogRangeDb) return 0;
        if (db >= 0) return 1;
        return (-Math.Log10(-db + LogOffsetDb) - LogRangeVal) / (LogOffsetVal - LogRangeVal);
    }

    public static double MulToDb(double mul) => mul <= 0 || double.IsNaN(mul) ? double.NegativeInfinity : 20 * Math.Log10(mul);

    public static double DbToMul(double db) => double.IsNegativeInfinity(db) || double.IsNaN(db) ? 0 : Math.Pow(10, db / 20);

    /// <summary>How full a meter is (0…1) on the −60 to 0 dB scale.</summary>
    public static double MeterFraction(double db) =>
        double.IsNaN(db) || db <= MeterFloorDb ? 0 : db >= 0 ? 1 : (db - MeterFloorDb) / -MeterFloorDb;

    /// <summary>"ok" (green), "loud" (yellow) or "too-loud" (red), for CSS.</summary>
    public static string MeterZone(double db) => db >= MeterRedDb ? "too-loud" : db >= MeterYellowDb ? "loud" : "ok";

    public static string FormatDb(double db) =>
        double.IsNegativeInfinity(db) || db <= -100 ? "Silent" : string.Create(CultureInfo.InvariantCulture, $"{(Math.Abs(db) < 0.05 ? 0 : db):0.0} dB");

    /// <summary>The volume to send: OBS accepts −100…+26 dB; −∞ is sent as a 0 multiplier.</summary>
    public static (string Field, double Value) VolumeRequest(double db) =>
        double.IsNegativeInfinity(db) || double.IsNaN(db) || db <= SliderFloorDb ? ("inputVolumeMul", 0) : ("inputVolumeDb", Math.Clamp(db, -100, 26));
}
