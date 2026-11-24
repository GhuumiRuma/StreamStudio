using Microsoft.Extensions.Logging;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Storage;

namespace StreamStudio.App.Recording;

/// <summary>
/// Made-up microphones and speakers that play steady tones, for end-to-end tests and screenshots of a test copy of the
/// app. The test copy never opens her real devices; these stand in for them. They are used only when a test asks for
/// them with <see cref="Variable"/> in a copy with its own data root, so they can't show up in her real app.
/// </summary>
internal sealed class FakeAudioDevices(TimeProvider time, ILogger<FakeAudioDevices> logger) : IAudioDeviceCatalog, IAudioInputFactory
{
    /// <summary>Said in the log the first time a made-up device is used, so a test can check it never opened a real one.</summary>
    internal const string AnnouncedInLog = "The recorder is using made-up test devices, not the real microphone or speakers.";

    internal const string Variable = "STREAMSTUDIO_TEST_FAKE_AUDIO";
    internal const string MicrophoneId = "fake-microphone";
    internal const string SecondMicrophoneId = "fake-microphone-2";
    internal const string SpeakersId = "fake-speakers";

    /// <summary>The pitches the made-up devices play, so a test can tell which of them was recorded.</summary>
    internal const double MicrophoneHertz = 440;
    internal const double SecondMicrophoneHertz = 660;
    internal const double SpeakersHertz = 880;

    /// <summary>The made-up speakers are silent for this long after listening starts, then play their tone.</summary>
    internal static readonly TimeSpan SpeakersQuietFor = TimeSpan.FromSeconds(1);

    private const int SampleRate = 48000;
    private const int PacketFrames = SampleRate / 100;
    private const long UnitsPerSecond = 10_000_000;
    private const float Loudness = 0.25f;

    private int _announced;

    internal static bool Enabled(Func<string, string?> environment) =>
        string.Equals(environment(Variable), "1", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable));

    public IReadOnlyList<AudioDeviceInfo> Microphones()
    {
        Announce();
        return
        [
            new AudioDeviceInfo(MicrophoneId, "Test microphone", true),
            new AudioDeviceInfo(SecondMicrophoneId, "Second test microphone", false),
        ];
    }

    public IReadOnlyList<AudioDeviceInfo> Speakers()
    {
        Announce();
        return [new AudioDeviceInfo(SpeakersId, "Test speakers", true)];
    }

    public IAudioInput Open(RecorderSource source, string? deviceId)
    {
        Announce();
        if (source == RecorderSource.Speakers)
        {
            return deviceId is null or SpeakersId
                ? new FakeInput(time, "Test speakers", SpeakersHertz, SpeakersQuietFor)
                : throw new AudioInputException(AudioInputProblem.NoDevice);
        }

        return deviceId switch
        {
            null or MicrophoneId => new FakeInput(time, "Test microphone", MicrophoneHertz, TimeSpan.Zero),
            SecondMicrophoneId => new FakeInput(time, "Second test microphone", SecondMicrophoneHertz, TimeSpan.Zero),
            _ => throw new AudioInputException(AudioInputProblem.NoDevice),
        };
    }

    private void Announce()
    {
        if (Interlocked.Exchange(ref _announced, 1) == 0)
        {
            logger.LogInformation(AnnouncedInLog);
        }
    }

    /// <summary>A made-up device: a thread that hands over a steady tone as it would be heard, in real time, in pieces of 10 milliseconds.</summary>
    private sealed class FakeInput(TimeProvider time, string name, double hertz, TimeSpan quietFor) : IAudioInput
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private Thread? _thread;
        private bool _closed;

        public CaptureFormat Format { get; } = new(SampleRate, 2, 32, true);

        public string DeviceName => name;

        public event AudioPacketHandler? Packet;

        public event Action<AudioInputProblem?>? Stopped
        {
            add { }
            remove { }
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_closed || _thread is not null)
                {
                    return;
                }

                _thread = new Thread(Run) { IsBackground = true, Name = "Made-up audio device" };
                _thread.Start();
            }
        }

        public void Stop() => Dispose();

        public void Dispose()
        {
            Thread? thread;
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                thread = _thread;
                _stop.Cancel();
            }

            if (thread is not null && thread != Thread.CurrentThread)
            {
                thread.Join(TimeSpan.FromSeconds(2));
            }

            _stop.Dispose();
        }

        private void Run()
        {
            var token = _stop.Token;
            var begin = time.GetTimestamp();
            var beganAt = (long)((Int128)begin * UnitsPerSecond / time.TimestampFrequency);
            var quietFrames = (long)(quietFor.TotalSeconds * SampleRate);
            var buffer = new byte[PacketFrames * 2 * sizeof(float)];
            var sent = 0L;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var elapsed = (long)((Int128)(time.GetTimestamp() - begin) * UnitsPerSecond / time.TimestampFrequency);
                    if (elapsed * SampleRate / UnitsPerSecond - sent < PacketFrames)
                    {
                        token.WaitHandle.WaitOne(2);
                        continue;
                    }

                    Fill(buffer, sent, quietFrames);
                    Packet?.Invoke(buffer, beganAt + sent * UnitsPerSecond / SampleRate, silent: false, discontinuity: sent == 0);
                    sent += PacketFrames;
                }
            }
            catch (ObjectDisposedException)
            {
                // Closed while waiting.
            }
        }

        private void Fill(byte[] buffer, long first, long quietFrames)
        {
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer.AsSpan());
            for (var i = 0; i < PacketFrames; i++)
            {
                var frame = first + i;
                var value = frame < quietFrames ? 0f : Loudness * (float)Math.Sin(2 * Math.PI * hertz * frame / SampleRate);
                samples[i * 2] = value;
                samples[i * 2 + 1] = value;
            }
        }
    }
}
