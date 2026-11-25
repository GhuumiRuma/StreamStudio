using System.Globalization;
using System.Text;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Presentation.Recording;

/// <summary>One thing the recorder can listen to: a device, or null for the one Windows uses.</summary>
public sealed record DeviceChoice(string? Id, string Name);

/// <summary>Why the recorder has something to say. The words are the presenter's.</summary>
public enum RecorderNotice
{
    None,
    StoppedAtLimit,
    Silent,
    TooShort,
    Trimmed,
    DevicesLost,
    SaveFailed,
}

/// <summary>What the recorder will do when she says she's sure she wants to throw her recording away.</summary>
public enum RecorderConfirm
{
    None,
    Close,
    RecordAgain,
}

/// <summary>What the recorder knows about one source: the facts, before they're put into words.</summary>
/// <param name="Open">It is being listened to right now.</param>
/// <param name="SelectedId">The device in use, or null for the one Windows uses.</param>
/// <param name="Peak">How loud it was just now, from 0 to 1.</param>
public sealed record RecorderSourceState(
    RecorderSource Source,
    bool On,
    bool Opening,
    bool Open,
    IReadOnlyList<AudioDeviceInfo> Devices,
    string? SelectedId,
    float Peak,
    AudioInputProblem? Problem);

/// <summary>Everything the recorder knows, before it's put into words. The recorder session makes it; the presenter reads it.</summary>
public sealed record RecorderState(
    RecorderPhase Phase,
    RecorderSourceState Microphone,
    RecorderSourceState Speakers,
    int ElapsedMs,
    float[] Waveform,
    int WaveformVersion,
    int LengthMs,
    int StartMs,
    int EndMs,
    string Name,
    bool CanSave,
    RecorderNotice Notice,
    RecorderConfirm Confirm);

/// <summary>One source's row in the recorder window. Everything in it is plain text or a number.</summary>
/// <param name="Level">How loud it is right now, from 0 to 100.</param>
/// <param name="SelectedIndex">Where the device in use is in <paramref name="Choices"/>.</param>
/// <param name="CanRetry">It isn't being listened to, and listening can be tried again.</param>
public sealed record RecorderSourceView(
    RecorderSource Source,
    string Label,
    bool On,
    bool CanChange,
    IReadOnlyList<DeviceChoice> Choices,
    int SelectedIndex,
    int Level,
    string? Problem,
    bool CanOpenPrivacySettings,
    bool CanRetry)
{
    public bool Equals(RecorderSourceView? other) =>
        other is not null
        && Source == other.Source
        && Label == other.Label
        && On == other.On
        && CanChange == other.CanChange
        && Choices.SequenceEqual(other.Choices)
        && SelectedIndex == other.SelectedIndex
        && Level == other.Level
        && Problem == other.Problem
        && CanOpenPrivacySettings == other.CanOpenPrivacySettings
        && CanRetry == other.CanRetry;

    public override int GetHashCode() => HashCode.Combine(Source, On, CanChange, Choices.Count, SelectedIndex, Level, Problem, CanRetry);
}

/// <summary>
/// Everything the recorder window shows. Two views are equal when the window would look the same, so it only redraws
/// when something she can see changed.
/// </summary>
/// <param name="Waveform">The picture of what was recorded; another picture has another <paramref name="WaveformVersion"/>.</param>
public sealed record RecorderView(
    RecorderPhase Phase,
    RecorderSourceView Microphone,
    RecorderSourceView Speakers,
    bool ShowsHeadphonesHint,
    string RecordLabel,
    bool CanRecord,
    string TimeText,
    string? Message,
    bool MessageIsProblem,
    float[] Waveform,
    int WaveformVersion,
    int LengthMs,
    int StartMs,
    int EndMs,
    string StartText,
    string EndText,
    string SelectionText,
    string Name,
    bool CanSave,
    bool Confirming,
    string KeepLabel)
{
    public bool Equals(RecorderView? other) =>
        other is not null
        && Phase == other.Phase
        && Microphone.Equals(other.Microphone)
        && Speakers.Equals(other.Speakers)
        && ShowsHeadphonesHint == other.ShowsHeadphonesHint
        && RecordLabel == other.RecordLabel
        && CanRecord == other.CanRecord
        && TimeText == other.TimeText
        && Message == other.Message
        && MessageIsProblem == other.MessageIsProblem
        && WaveformVersion == other.WaveformVersion
        && LengthMs == other.LengthMs
        && StartMs == other.StartMs
        && EndMs == other.EndMs
        && StartText == other.StartText
        && EndText == other.EndText
        && SelectionText == other.SelectionText
        && Name == other.Name
        && CanSave == other.CanSave
        && Confirming == other.Confirming
        && KeepLabel == other.KeepLabel;

    public override int GetHashCode() => HashCode.Combine(Phase, Microphone, Speakers, TimeText, Message, WaveformVersion, HashCode.Combine(StartMs, EndMs, Name, CanSave, Confirming));
}

/// <summary>The words and buttons of the sound recorder (0.13.0).</summary>
public static class RecorderPresenter
{
    public const string Title = "Record a sound";
    public const string CloseName = "Close recorder";
    public const string MicrophoneLabel = "Microphone (input)";
    public const string SpeakersLabel = "Speakers or headphones (output)";
    public const string HeadphonesHint = "Use headphones so the microphone doesn't hear the speakers.";
    public const string RecordLabel = "Record";
    public const string StopLabel = "Stop";
    public const string ReadyTime = "Up to 1 minute";
    public const string StartLabel = "Start";
    public const string EndLabel = "End";
    public const string PlayLabel = "Play";
    public const string StopPlayLabel = "Stop playing";
    public const string NameLabel = "Name";
    public const string SaveLabel = "Save sound";
    public const string SavingLabel = "Saving…";
    public const string RecordAgainLabel = "Record again";
    public const string DiscardLabel = "Discard";
    public const string ConfirmText = "Throw this recording away?";
    public const string KeepRecordingLabel = "Keep recording";
    public const string KeepItLabel = "Keep it";
    public const string ThrowAwayLabel = "Throw away";
    public const string RetryLabel = "Try again";
    public const string PrivacyLabel = "Open Windows settings";

    /// <summary>The Windows settings page for the microphone. It's a fixed address, so it's opened by the window, not by a link.</summary>
    public const string PrivacyUri = "ms-settings:privacy-microphone";

    /// <summary>The Record button next to the places that take a sound.</summary>
    public const string ButtonLabel = "Record";
    public const string ButtonHint = "Record a sound with your microphone, your speakers or both";
    public const string ButtonBusyHint = "The recorder is open already";
    public const string OpenFailed = "The recorder couldn't open. Try again, and if it keeps happening, close Stream Studio and open it again.";

    public const string NothingOn = "Turn on the microphone, the speakers, or both.";
    public const string StoppedAtLimit = "Stopped after 1 minute, the longest a recorded sound can be.";
    public const string Silent = "I didn't hear anything. Check the devices, and that the microphone isn't muted or blocked in Windows, then record again.";
    public const string TooShort = "That was too short to save. Record again.";
    public const string Trimmed = "I cut the quiet at the start and end. Drag Start and End to change that.";
    public const string DevicesLost = "The devices were disconnected, so recording stopped.";
    public const string SaveFailed = "Couldn't save the sound. Try again, or record it again.";

    public const string NoMicrophone = "No microphone found";
    public const string NoSpeakers = "No speakers or headphones found";
    public const string DefaultDevice = "Default";

    /// <summary>The shortest recording that can be saved.</summary>
    public const int MinSaveMs = 100;

    /// <summary>A recording this long or longer asks before it's thrown away.</summary>
    public const int ConfirmAfterMs = 1000;

    private const int MaxDeviceNameLength = 80;

    /// <summary>Everything the window shows for what the recorder knows.</summary>
    public static RecorderView View(RecorderState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var ready = state.Phase == RecorderPhase.Ready;
        var recording = state.Phase == RecorderPhase.Recording;
        var review = state.Phase is RecorderPhase.Review or RecorderPhase.Saving;
        var mic = Source(state.Microphone, ready);
        var speakers = Source(state.Speakers, ready);
        var neitherOn = !state.Microphone.On && !state.Speakers.On;
        var canRecord = recording || ready && (Listening(state.Microphone) || Listening(state.Speakers));
        var (message, problem) = ready && neitherOn ? (NothingOn, false) : NoticeText(state.Notice);
        return new RecorderView(
            state.Phase,
            mic,
            speakers,
            state.Microphone.On && state.Speakers.On,
            recording ? StopLabel : RecordLabel,
            canRecord,
            ready ? ReadyTime : recording ? $"{Clock(state.ElapsedMs)} of {Clock(MaxMs)}" : string.Empty,
            message,
            problem,
            state.Waveform,
            state.WaveformVersion,
            state.LengthMs,
            state.StartMs,
            state.EndMs,
            Stamp(state.StartMs),
            Stamp(state.EndMs),
            review ? $"Keeping {Seconds(state.EndMs - state.StartMs)} of {Seconds(state.LengthMs)} seconds" : string.Empty,
            state.Name,
            state.CanSave,
            state.Confirm != RecorderConfirm.None,
            recording ? KeepRecordingLabel : KeepItLabel);
    }

    /// <summary>The longest a recording can be, in milliseconds.</summary>
    public const int MaxMs = RecordingTimeline.MaxSeconds * 1000;

    private static bool Listening(RecorderSourceState source) => source.On && source.Open;

    private static RecorderSourceView Source(RecorderSourceState source, bool canChange)
    {
        var choices = Choices(source);
        var index = Math.Max(0, choices.ToList().FindIndex(c => c.Id == source.SelectedId));
        var problem = source.On && source.Problem is { } why ? ProblemText(source.Source, why) : null;
        return new RecorderSourceView(
            source.Source,
            source.Source == RecorderSource.Microphone ? MicrophoneLabel : SpeakersLabel,
            source.On,
            canChange,
            choices,
            index,
            source.Open ? Level(source.Peak) : 0,
            problem,
            problem is not null && source.Source == RecorderSource.Microphone && source.Problem == AudioInputProblem.AccessDenied,
            problem is not null && canChange && !source.Opening);
    }

    /// <summary>"Default: …" first (the device Windows uses now), then each device by name.</summary>
    public static IReadOnlyList<DeviceChoice> Choices(RecorderSourceState source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Devices.Count == 0)
        {
            var none = source.Problem == AudioInputProblem.NoDevice
                ? source.Source == RecorderSource.Microphone ? NoMicrophone : NoSpeakers
                : DefaultDevice;
            return [new DeviceChoice(null, none)];
        }

        var standard = source.Devices.FirstOrDefault(d => d.IsDefault);
        var choices = new List<DeviceChoice>(source.Devices.Count + 1)
        {
            new(null, standard is null ? DefaultDevice : $"{DefaultDevice}: {DeviceName(standard.Name)}"),
        };
        choices.AddRange(source.Devices.Select(d => new DeviceChoice(d.Id, DeviceName(d.Name))));
        return choices;
    }

    /// <summary>What's wrong with a source, in plain words.</summary>
    public static string ProblemText(RecorderSource source, AudioInputProblem problem) => problem switch
    {
        AudioInputProblem.NoDevice => source == RecorderSource.Microphone ? "No microphone found." : "No speakers or headphones found.",
        AudioInputProblem.AccessDenied when source == RecorderSource.Microphone => "Windows is blocking microphone access for Stream Studio.",
        AudioInputProblem.InUse => "Another app is using this device on its own, so Stream Studio can't listen to it.",
        AudioInputProblem.Lost => "This device was disconnected.",
        _ => "Couldn't listen to this device. Try another one.",
    };

    /// <summary>The words for a notice, and whether it's a problem (it's drawn as one) rather than a hint.</summary>
    public static (string? Text, bool IsProblem) NoticeText(RecorderNotice notice) => notice switch
    {
        RecorderNotice.StoppedAtLimit => (StoppedAtLimit, false),
        RecorderNotice.Silent => (Silent, true),
        RecorderNotice.TooShort => (TooShort, true),
        RecorderNotice.Trimmed => (Trimmed, false),
        RecorderNotice.DevicesLost => (DevicesLost, true),
        RecorderNotice.SaveFailed => (SaveFailed, true),
        _ => (null, false),
    };

    /// <summary>How loud a sound is on the level bar, from 0 (quieter than -60 dB) to 100 (as loud as it gets).</summary>
    public static int Level(float peak)
    {
        if (!(peak > 0.001f))
        {
            return 0;
        }

        var decibels = 20 * MathF.Log10(MathF.Min(peak, 1f));
        return (int)MathF.Round(Math.Clamp((decibels + 60f) / 60f, 0f, 1f) * 100f);
    }

    /// <summary>A length as minutes and seconds: 0:07.</summary>
    public static string Clock(int milliseconds)
    {
        var seconds = Math.Max(0, milliseconds) / 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    /// <summary>A place in a recording to a tenth of a second: 0:07.3.</summary>
    public static string Stamp(int milliseconds)
    {
        var tenths = Math.Max(0, milliseconds) / 100;
        return string.Create(CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}");
    }

    /// <summary>Seconds to a tenth: 7.3.</summary>
    public static string Seconds(int milliseconds)
    {
        var tenths = Math.Max(0, milliseconds) / 100;
        return string.Create(CultureInfo.InvariantCulture, $"{tenths / 10}.{tenths % 10}");
    }

    /// <summary>A device's name on one line, without control characters, cut short with "…" when it's long.</summary>
    public static string DeviceName(string? name)
    {
        var plain = new StringBuilder();
        var space = false;
        foreach (var c in name ?? string.Empty)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = plain.Length > 0;
                continue;
            }

            if (space)
            {
                plain.Append(' ');
                space = false;
            }

            plain.Append(c);
        }

        if (plain.Length == 0)
        {
            return "Unnamed device";
        }

        if (plain.Length <= MaxDeviceNameLength)
        {
            return plain.ToString();
        }

        var cut = new StringBuilder(MaxDeviceNameLength);
        var elements = StringInfo.GetTextElementEnumerator(plain.ToString());
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (cut.Length + element.Length > MaxDeviceNameLength - 1)
            {
                break;
            }

            cut.Append(element);
        }

        return cut.ToString().TrimEnd() + "…";
    }
}
