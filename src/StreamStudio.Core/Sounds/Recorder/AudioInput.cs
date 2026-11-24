using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Sounds.Recorder;

/// <summary>What the recorder listens to.</summary>
public enum RecorderSource
{
    /// <summary>A microphone, or anything else that sound goes into.</summary>
    Microphone,

    /// <summary>The speakers or headphones: whatever the PC is playing.</summary>
    Speakers,
}

/// <summary>Why a device couldn't be listened to, or stopped being listened to.</summary>
public enum AudioInputProblem
{
    /// <summary>There is no such device (any more).</summary>
    NoDevice,

    /// <summary>Windows is blocking this app from the microphone (Settings, Privacy, Microphone).</summary>
    AccessDenied,

    /// <summary>Another app has the device to itself.</summary>
    InUse,

    /// <summary>Anything else.</summary>
    Failed,

    /// <summary>It was listening, and the device went away (unplugged, or Windows changed it).</summary>
    Lost,
}

public sealed class AudioInputException : Exception
{
    public AudioInputException(AudioInputProblem problem, string? message = null, Exception? inner = null)
        : base(message ?? problem.ToString(), inner)
    {
        Problem = problem;
    }

    public AudioInputProblem Problem { get; }
}

/// <summary>One device Windows has, to pick from.</summary>
/// <param name="Id">Windows' own id for it; it stays the same between runs.</param>
/// <param name="IsDefault">It is the one Windows uses unless told otherwise.</param>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>The microphones and the speakers or headphones Windows has right now.</summary>
public interface IAudioDeviceCatalog
{
    IReadOnlyList<AudioDeviceInfo> Microphones();

    IReadOnlyList<AudioDeviceInfo> Speakers();
}

/// <summary>
/// A piece of sound from a device. It is only good while this runs, so copy what's needed.
/// </summary>
/// <param name="timestamp100ns">
/// When its first sample was heard, always in tenths of a microsecond (whatever the PC's clock ticks at), on the same
/// clock as <see cref="TimeProvider.GetTimestamp"/>. Windows stamps its sound this way, so it passes straight through.
/// </param>
/// <param name="silent">Windows says it's silence (the bytes may be anything).</param>
/// <param name="discontinuity">Some sound before it was lost.</param>
public delegate void AudioPacketHandler(ReadOnlySpan<byte> data, long timestamp100ns, bool silent, bool discontinuity);

/// <summary>A device being listened to.</summary>
public interface IAudioInput : IDisposable
{
    CaptureFormat Format { get; }

    string DeviceName { get; }

    /// <summary>Sound comes in, on the device's own thread, in pieces of about 10 to 100 milliseconds.</summary>
    event AudioPacketHandler? Packet;

    /// <summary>Listening ended without being asked to: null when it just ended, else why.</summary>
    event Action<AudioInputProblem?>? Stopped;

    void Start();

    void Stop();
}

/// <summary>Opens devices to listen to.</summary>
public interface IAudioInputFactory
{
    /// <summary>
    /// Opens a device and says what it hands over, without listening yet. <paramref name="deviceId"/> is null for the
    /// one Windows uses. This can take a moment (and a stuck driver can take longer), so call it off the screen's thread.
    /// </summary>
    /// <exception cref="AudioInputException">It can't be listened to.</exception>
    IAudioInput Open(RecorderSource source, string? deviceId);
}
