using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Events;

/// <summary>
/// obs-websocket's InputVolumeMeters event: every 50 ms, the levels of each active input with audio, as
/// <c>[magnitude, peak, input peak]</c> per channel. libobs' volume meters do the measuring; they exist only while the
/// app wants the event (a mixer is on screen). Use on the dispatcher thread.
/// </summary>
internal sealed class VolumeMeters : IDisposable
{
    public const string EventType = "InputVolumeMeters";
    internal const int LevelsPerChannel = 3;
    private const string Category = "meters";
    private const int MaxChannels = 8;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);
    private static readonly long StaleAfter = Stopwatch.Frequency * 3 / 10;

    // Meters by the id handed to libobs' callback, so a callback can never reach a freed meter.
    private static readonly ConcurrentDictionary<nint, Meter> s_meters = new();
    private static long s_nextId;

    private readonly IEngineEvents _events;
    private readonly Dictionary<nint, Meter> _meters = [];
    private readonly List<nint> _gone = [];
    private PeriodicTimer? _timer;

    public VolumeMeters(IEngineEvents events)
    {
        _events = events;
    }

    public bool Enabled => _timer is not null;

    /// <summary>How many inputs are metered (for tests and stats).</summary>
    public int Count => _meters.Count;

    public void SetEnabled(bool enabled)
    {
        if (enabled == Enabled)
        {
            return;
        }

        if (!enabled)
        {
            _timer!.Dispose();
            _timer = null;
            foreach (var source in _meters.Keys.ToList())
            {
                Remove(source);
            }

            return;
        }

        var timer = new PeriodicTimer(Interval);
        _timer = timer;
        var sources = ObsEnum.Sources();
        try
        {
            foreach (var source in sources)
            {
                Add(source.Handle);
            }
        }
        finally
        {
            ObsEnum.DisposeAll(sources);
        }

        _ = RunAsync(timer);
    }

    /// <summary>Meters an input (when metering is on and it has audio). Safe to call again for the same input.</summary>
    public unsafe void Add(nint source)
    {
        if (!Enabled || source == 0 || Obs.obs_source_get_type(source) != ObsSourceType.Input || !ObsObjects.HasAudio(source))
        {
            return;
        }

        if (_meters.TryGetValue(source, out var existing))
        {
            var alive = Obs.obs_weak_source_get_source(existing.Weak);
            if (alive != 0)
            {
                Obs.obs_source_release(alive);
                return;
            }

            // The old input at this address is gone.
            Remove(source);
        }

        var volmeter = Obs.obs_volmeter_create(ObsFaderType.Log);
        if (volmeter == 0)
        {
            return;
        }

        if (!Obs.obs_volmeter_attach_source(volmeter, source))
        {
            Obs.obs_volmeter_destroy(volmeter);
            EngineLog.Current.Warn(Category, $"Couldn't meter \"{ObsObjects.Name(source)}\".");
            return;
        }

        var meter = new Meter(volmeter, Obs.obs_source_get_weak_source(source), (nint)Interlocked.Increment(ref s_nextId));
        s_meters[meter.Id] = meter;
        _meters[source] = meter;
        Obs.obs_volmeter_add_callback(volmeter, &OnLevels, meter.Id);
    }

    public void Dispose() => SetEnabled(false);

    private async Task RunAsync(PeriodicTimer timer)
    {
        try
        {
            // Continues on the dispatcher thread (its synchronization context).
            while (await timer.WaitForNextTickAsync())
            {
                if (_timer != timer)
                {
                    return;
                }

                Tick();
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "The volume meters stopped.", ex);
        }
    }

    private void Tick()
    {
        if (!_events.Wants(EventType))
        {
            return;
        }

        _events.Emit(EventType, this, static (writer, meters) => meters.WriteInputs(writer, Stopwatch.GetTimestamp()), droppable: true);
        foreach (var pointer in _gone)
        {
            Remove(pointer);
        }

        _gone.Clear();
    }

    /// <summary>Writes the event's data, <c>{"inputs":[…]}</c>, without building it in memory first.</summary>
    private void WriteInputs(Utf8JsonWriter writer, long now)
    {
        Span<float> levels = stackalloc float[LevelsPerChannel * MaxChannels];
        writer.WriteStartObject();
        writer.WriteStartArray("inputs"u8);
        foreach (var (pointer, meter) in _meters)
        {
            var source = Obs.obs_weak_source_get_source(meter.Weak);
            if (source == 0)
            {
                _gone.Add(pointer);
                continue;
            }

            try
            {
                if (!Obs.obs_source_active(source))
                {
                    continue;
                }

                var channels = Math.Clamp(Obs.obs_volmeter_get_nr_channels(meter.Volmeter), 1, MaxChannels);
                var read = levels[..(LevelsPerChannel * channels)];
                meter.Read(read, now);
                writer.WriteStartObject();
                WriteText(writer, "inputName"u8, Obs.obs_source_get_name(source));
                WriteText(writer, "inputUuid"u8, Obs.obs_source_get_uuid(source));
                writer.WritePropertyName("inputLevelsMul"u8);
                WriteLevels(writer, read);
                writer.WriteEndObject();
            }
            finally
            {
                Obs.obs_source_release(source);
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Writes a libobs string straight from its UTF-8 bytes (decoding it only if it isn't valid UTF-8).</summary>
    private static void WriteText(Utf8JsonWriter writer, ReadOnlySpan<byte> name, nint text)
    {
        var bytes = Utf8.View(text);
        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            writer.WriteString(name, bytes);
        }
        else
        {
            writer.WriteString(name, Utf8.Read(text));
        }
    }

    /// <summary>Writes <c>[[magnitude, peak, input peak], …]</c>, one array per channel.</summary>
    internal static void WriteLevels(Utf8JsonWriter writer, ReadOnlySpan<float> levels)
    {
        writer.WriteStartArray();
        for (var i = 0; i + LevelsPerChannel <= levels.Length; i += LevelsPerChannel)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(levels[i]);
            writer.WriteNumberValue(levels[i + 1]);
            writer.WriteNumberValue(levels[i + 2]);
            writer.WriteEndArray();
        }

        writer.WriteEndArray();
    }

    private unsafe void Remove(nint source)
    {
        if (!_meters.Remove(source, out var meter))
        {
            return;
        }

        // Once remove_callback returns, no callback is running for this meter.
        Obs.obs_volmeter_remove_callback(meter.Volmeter, &OnLevels, meter.Id);
        Obs.obs_volmeter_destroy(meter.Volmeter);
        s_meters.TryRemove(meter.Id, out _);
        Obs.obs_weak_source_release(meter.Weak);
    }

    /// <summary>Runs on libobs' audio thread with dB values for every channel (−∞ for silence or muted).</summary>
    [UnmanagedCallersOnly]
    private static unsafe void OnLevels(nint id, float* magnitude, float* peak, float* inputPeak)
    {
        try
        {
            if (s_meters.TryGetValue(id, out var meter))
            {
                meter.Update(new ReadOnlySpan<float>(magnitude, MaxChannels), new ReadOnlySpan<float>(peak, MaxChannels), new ReadOnlySpan<float>(inputPeak, MaxChannels));
            }
        }
        catch
        {
            // Never let an exception cross into libobs.
        }
    }

    internal static float DbToMul(float db) => float.IsFinite(db) ? MathF.Pow(10f, db / 20f) : 0f;

    /// <summary>
    /// One input's meter. Peaks are the highest since the app last read them. libobs' audio thread hands it dB values
    /// for every channel about 47 times a second; they're only converted to multipliers when read (20 times a second),
    /// for the channels the input has.
    /// </summary>
    internal sealed class Meter(nint volmeter, nint weak, nint id)
    {
        private readonly Lock _gate = new();
        private readonly float[] _magnitudeDb = new float[MaxChannels];
        private readonly float[] _peakDb = new float[MaxChannels];
        private readonly float[] _inputPeakDb = new float[MaxChannels];
        private long _lastUpdate;
        private bool _read = true;

        public nint Volmeter { get; } = volmeter;

        public nint Weak { get; } = weak;

        public nint Id { get; } = id;

        public void Update(ReadOnlySpan<float> magnitudeDb, ReadOnlySpan<float> peakDb, ReadOnlySpan<float> inputPeakDb, long? now = null)
        {
            lock (_gate)
            {
                for (var i = 0; i < MaxChannels; i++)
                {
                    var peak = Silent(peakDb[i]);
                    var inputPeak = Silent(inputPeakDb[i]);
                    _magnitudeDb[i] = magnitudeDb[i];
                    _peakDb[i] = _read ? peak : Math.Max(_peakDb[i], peak);
                    _inputPeakDb[i] = _read ? inputPeak : Math.Max(_inputPeakDb[i], inputPeak);
                }

                _read = false;
                _lastUpdate = now ?? Stopwatch.GetTimestamp();
            }
        }

        /// <summary>
        /// Fills <paramref name="levels"/> with <c>magnitude, peak, input peak</c> multipliers for each channel (three
        /// per channel); zeros once nothing has arrived for 0.3 s (like obs-websocket).
        /// </summary>
        public void Read(Span<float> levels, long now)
        {
            var channels = Math.Min(levels.Length / LevelsPerChannel, MaxChannels);
            bool stale;
            lock (_gate)
            {
                stale = _lastUpdate == 0 || now - _lastUpdate > StaleAfter;
                if (!stale)
                {
                    for (var i = 0; i < channels; i++)
                    {
                        levels[i * LevelsPerChannel] = _magnitudeDb[i];
                        levels[(i * LevelsPerChannel) + 1] = _peakDb[i];
                        levels[(i * LevelsPerChannel) + 2] = _inputPeakDb[i];
                    }
                }
                else
                {
                    _lastUpdate = 0;
                }

                _read = true;
            }

            // Converted outside the lock, so the audio thread never waits for it.
            for (var i = 0; i < channels * LevelsPerChannel; i++)
            {
                levels[i] = stale ? 0f : DbToMul(levels[i]);
            }
        }

        // DbToMul turns anything that isn't finite into 0, the same as silence, so the loudest peak in dB is also the
        // loudest multiplier.
        private static float Silent(float db) => float.IsFinite(db) ? db : float.NegativeInfinity;
    }
}
