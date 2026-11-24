using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>A device being listened to, that sends whatever the test gives it.</summary>
internal sealed class FakeAudioInput(RecorderSource source, string? deviceId, CaptureFormat format) : IAudioInput
{
    private int _started;
    private int _disposed;

    public RecorderSource Source { get; } = source;

    public string? DeviceId { get; } = deviceId;

    public CaptureFormat Format { get; } = format;

    public string DeviceName => $"Fake {Source} {DeviceId ?? "default"}";

    public Exception? StartFails { get; set; }

    public int StartCalls => Volatile.Read(ref _started);

    public bool IsDisposed => Volatile.Read(ref _disposed) > 0;

    public event AudioPacketHandler? Packet;

    public event Action<AudioInputProblem?>? Stopped;

    public void Start()
    {
        Interlocked.Increment(ref _started);
        if (StartFails is not null)
        {
            throw StartFails;
        }
    }

    public void Stop()
    {
    }

    public void Dispose() => Interlocked.Increment(ref _disposed);

    /// <summary>Sound arrives: 32-bit decimals, as many channels as the format says.</summary>
    public void Send(float[] samples, long timestamp, bool silent = false, bool discontinuity = false) =>
        Packet?.Invoke(Tone.Bytes(samples), timestamp, silent, discontinuity);

    /// <summary>The device goes away by itself.</summary>
    public void Lose(AudioInputProblem? why = null) => Stopped?.Invoke(why);
}

/// <summary>Opens fake devices, and remembers every one it opened.</summary>
internal sealed class FakeAudioInputFactory : IAudioInputFactory
{
    private readonly object _gate = new();
    private readonly List<FakeAudioInput> _inputs = [];

    public CaptureFormat MicrophoneFormat { get; set; } = new(48000, 2, 32, true);

    public CaptureFormat SpeakersFormat { get; set; } = new(48000, 2, 32, true);

    /// <summary>Runs when a device is asked for, before it's made; it can wait, or throw.</summary>
    public Action<RecorderSource, string?>? Opening { get; set; }

    public Func<RecorderSource, string?, Exception?>? Fails { get; set; }

    /// <summary>Makes a device that opens fine but can't start listening.</summary>
    public Func<RecorderSource, string?, Exception?>? StartFails { get; set; }

    public IReadOnlyList<FakeAudioInput> Inputs
    {
        get { lock (_gate) return [.. _inputs]; }
    }

    public IAudioInput Open(RecorderSource source, string? deviceId)
    {
        Opening?.Invoke(source, deviceId);
        if (Fails?.Invoke(source, deviceId) is { } failure)
        {
            throw failure;
        }

        var input = new FakeAudioInput(source, deviceId, source == RecorderSource.Microphone ? MicrophoneFormat : SpeakersFormat)
        {
            StartFails = StartFails?.Invoke(source, deviceId),
        };
        lock (_gate)
        {
            _inputs.Add(input);
        }

        return input;
    }

    public FakeAudioInput Latest(RecorderSource source) => Inputs.Last(i => i.Source == source);

    public int Opened(RecorderSource source) => Inputs.Count(i => i.Source == source);
}

internal sealed class FakeAudioCatalog : IAudioDeviceCatalog
{
    public List<AudioDeviceInfo> MicrophoneList { get; set; } = [new("mic-a", "Mic A", true), new("mic-b", "Mic B", false)];

    public List<AudioDeviceInfo> SpeakerList { get; set; } = [new("spk-a", "Speakers A", true)];

    public Exception? Fails { get; set; }

    public IReadOnlyList<AudioDeviceInfo> Microphones() => Fails is null ? [.. MicrophoneList] : throw Fails;

    public IReadOnlyList<AudioDeviceInfo> Speakers() => Fails is null ? [.. SpeakerList] : throw Fails;
}

/// <summary>A recorder window that does nothing but keep count.</summary>
internal sealed class FakeRecorderHost : IRecorderWindowHost
{
    private RecorderSession? _last;
    private int _opens;
    private int _closed;
    private int _broughtToFront;

    public Exception? OpenFails { get; set; }

    /// <summary>How many times a window was opened.</summary>
    public int Opens => Volatile.Read(ref _opens);

    public int Closed => Volatile.Read(ref _closed);

    public int BroughtToFront => Volatile.Read(ref _broughtToFront);

    /// <summary>The session the window was opened for most recently.</summary>
    public RecorderSession Last => Volatile.Read(ref _last) ?? throw new InvalidOperationException("No window was opened.");

    public void Open(RecorderSession session)
    {
        if (OpenFails is not null)
        {
            throw OpenFails;
        }

        Volatile.Write(ref _last, session);
        Interlocked.Increment(ref _opens);
    }

    public void Close() => Interlocked.Increment(ref _closed);

    public void BringToFront() => Interlocked.Increment(ref _broughtToFront);
}

/// <summary>Settings kept in memory; it counts how many times they were saved.</summary>
internal sealed class RecorderTestSettings : ISettingsService
{
    private int _updates;

    public AppSettings Current { get; } = new();

    public string? LoadWarning => null;

    public int Updates => Volatile.Read(ref _updates);

    public event EventHandler? Changed;

    public AppSettings Update(Action<AppSettings> mutate)
    {
        mutate(Current);
        Interlocked.Increment(ref _updates);
        Changed?.Invoke(this, EventArgs.Empty);
        return Current;
    }
}
