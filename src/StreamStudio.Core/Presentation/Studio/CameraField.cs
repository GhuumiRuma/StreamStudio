using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>
/// One of a camera's own settings as Add a source and Source settings show it: what a change to its field does to the
/// settings. A value the field can't have changes nothing.
/// </summary>
public sealed class CameraField
{
    private readonly Func<object?, Func<ObsDShowSettings, ObsDShowSettings>?> _change;

    private CameraField(Func<object?, Func<ObsDShowSettings, ObsDShowSettings>?> change) => _change = change;

    /// <summary>Ticked for "Use a different sound device".</summary>
    public static CameraField OtherSound { get; } = new(value => d => d with { UseCustomAudioDevice = FormValues.Checked(value) });

    public static CameraField SoundDevice { get; } = new(value => d => d with { AudioDeviceId = FormValues.Text(value) });

    public static CameraField FrameRate { get; } = new(value => long.TryParse(value?.ToString(), out var interval) ? d => d with { FrameInterval = interval } : null);

    public static CameraField VideoFormat { get; } = new(value => FormValues.IntOrNull(value) is { } format ? d => d with { VideoFormat = format } : null);

    public static CameraField Buffering { get; } = new(value => FormValues.IntOrNull(value) is { } buffering ? d => d with { Buffering = buffering } : null);

    public static CameraField KeepRunning { get; } = new(value => d => d with { KeepRunningWhenHidden = FormValues.Checked(value) });

    public static CameraField Flip { get; } = new(value => d => d with { FlipVertically = FormValues.Checked(value) });

    public static CameraField ColorSpace { get; } = new(value => d => d with { ColorSpace = FormValues.Text(value, "default") });

    public static CameraField ColorRange { get; } = new(value => d => d with { ColorRange = FormValues.Text(value, "default") });

    /// <summary>What the field sending <paramref name="value"/> does to the settings, or null when it isn't a value the field can have.</summary>
    public Func<ObsDShowSettings, ObsDShowSettings>? Change(object? value) => _change(value);
}
