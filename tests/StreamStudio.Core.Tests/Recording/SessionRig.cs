using System.Buffers.Binary;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>A recorder session with fake devices, a clock the test moves, and a folder of its own to save in.</summary>
internal sealed class SessionRig : IDisposable
{
    public const int Rate = RecordingTimeline.Rate;

    private readonly object _gate = new();
    private readonly List<RecorderSettings> _remembered = [];
    private long _recordStart;

    public SessionRig(RecorderSettings? settings = null, Action? beforeWrite = null, string? folder = null)
    {
        Folder = folder ?? Path.Combine(Path.GetTempPath(), "ss-recorder-" + Guid.NewGuid().ToString("N"));
        Session = new RecorderSession(Factory, Catalog, settings ?? new RecorderSettings(), Folder, Time, Remember)
        {
            BeforeWrite = beforeWrite,
        };
    }

    public FakeTimeProvider Time { get; } = new();

    public FakeAudioInputFactory Factory { get; } = new();

    public FakeAudioCatalog Catalog { get; } = new();

    public string Folder { get; }

    public RecorderSession Session { get; }

    public RecorderView View => Session.View;

    /// <summary>The devices she chose, as the session passed them on to be remembered.</summary>
    public IReadOnlyList<RecorderSettings> Remembered
    {
        get { lock (_gate) return [.. _remembered]; }
    }

    public FakeAudioInput Mic => Factory.Latest(RecorderSource.Microphone);

    public FakeAudioInput Speakers => Factory.Latest(RecorderSource.Speakers);

    /// <summary>Waits for something that happens on another thread.</summary>
    public static void WaitFor(Func<bool> condition, string what, int milliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail($"Waited {milliseconds} ms for {what}.");
            }

            Thread.Sleep(5);
        }
    }

    /// <summary>The device a source opened for the <paramref name="nth"/> time, once the session is listening to it.</summary>
    public FakeAudioInput Listening(RecorderSource source, int nth = 1)
    {
        FakeAudioInput? input = null;
        WaitFor(
            () =>
            {
                var opened = Factory.Inputs.Where(i => i.Source == source).ToList();
                input = opened.Count >= nth ? opened[nth - 1] : null;
                return input is { StartCalls: > 0 };
            },
            $"the {source} to be listened to ({nth})");
        return input!;
    }

    /// <summary>Presses Record. Sound is stamped as if it was heard at the number of seconds after this.</summary>
    public void Record()
    {
        _recordStart = Time.GetTimestamp();
        Session.Record();
    }

    /// <summary>A tone from <paramref name="at"/> seconds after Record, for <paramref name="seconds"/>, as a device would send it.</summary>
    public void Play(FakeAudioInput input, double hz, double amplitude, double seconds, double at = 0, int rate = Rate) =>
        Feed(input, Tone.Stereo(rate, hz, amplitude, seconds), at, rate);

    /// <summary>Sends sound in pieces of 10 milliseconds, stamped from <paramref name="at"/> seconds after Record.</summary>
    /// <param name="silent">The device says it's silence, whatever the bytes are.</param>
    /// <param name="lateBy">How many tenths of a microsecond later than they should be a piece's stamp is.</param>
    /// <param name="glitch">Whether the device flags a piece as having lost sound before it.</param>
    public void Feed(
        FakeAudioInput input,
        float[] stereo,
        double at = 0,
        int rate = Rate,
        bool silent = false,
        Func<int, long>? lateBy = null,
        Func<int, bool>? glitch = null)
    {
        var chunk = rate / 100;
        var frames = stereo.Length / 2;
        var index = 0;
        for (var from = 0; from < frames; from += chunk, index++)
        {
            var count = Math.Min(chunk, frames - from);
            var stamp = _recordStart + (long)Math.Round(at * 10_000_000) + (long)from * 10_000_000 / rate + (lateBy?.Invoke(index) ?? 0);
            input.Send(stereo.AsSpan(from * 2, count * 2).ToArray(), stamp, silent, glitch?.Invoke(index) ?? false);
        }
    }

    /// <summary>Starts listening, records a tone on the microphone for <paramref name="seconds"/> and stops.</summary>
    public async Task RecordToneAsync(double seconds, double hz = 440, double amplitude = 0.3)
    {
        await Session.StartAsync();
        Record();
        Play(Mic, hz, amplitude, seconds);
        Time.Advance(TimeSpan.FromSeconds(seconds));
        Session.Stop();
    }

    /// <summary>Keeps everything that was recorded, whatever was suggested.</summary>
    public void KeepAll()
    {
        Session.SetStart(0);
        Session.SetEnd(int.MaxValue);
    }

    /// <summary>The samples of a WAV file the recorder made, as stereo decimals.</summary>
    public static float[] Samples(byte[] wav)
    {
        var stereo = new float[(wav.Length - WavFile.HeaderBytes) / 2];
        for (var i = 0; i < stereo.Length; i++)
        {
            stereo[i] = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(WavFile.HeaderBytes + i * 2)) / 32768f;
        }

        return stereo;
    }

    public void Dispose()
    {
        Session.Dispose();
        try
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Remember(RecorderSettings settings)
    {
        lock (_gate)
        {
            _remembered.Add(settings);
        }
    }
}
