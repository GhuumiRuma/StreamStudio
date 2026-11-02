using System.Diagnostics;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

/// <summary>What the probe saw since the last <see cref="PreviewProbe.Reset"/>.</summary>
internal sealed record PreviewProbeStats(
    double Seconds,
    long FramesRead,
    double FramesPerSecond,
    long MissedFrames,
    long FailedReads,
    long LateFrames,
    double LatencyAverageMs,
    double LatencyP95Ms,
    double LatencyMaxMs,
    double IntervalAverageMs,
    double IntervalP95Ms,
    double IntervalMaxMs,
    double CopyAverageMs);

/// <summary>
/// Spike only: plays the part of the app. It opens the preview block through a second mapping (as another process
/// would), polls it every ~2 ms and measures what a viewer of the preview would get: frame rate, frames it never
/// saw, how old each frame was when it was picked up, and the gaps between frames.
/// </summary>
internal sealed unsafe class PreviewProbe : IDisposable
{
    /// <summary>A frame arriving this much later than the 30 fps rhythm (33 ms) counts as late.</summary>
    private const double LateIntervalMs = 50;

    private readonly PreviewMemory _memory;
    private readonly PreviewBufferReader _reader;
    private readonly byte[] _frame;
    private readonly Thread _thread;
    private readonly Lock _lock = new();
    private readonly List<double> _latencies = [];
    private readonly List<double> _intervals = [];
    private volatile bool _stopping;

    private long _windowStart;
    private long _framesRead;
    private long _missed;
    private long _failed;
    private long _late;
    private double _copyMs;
    private long _lastArrival;
    private uint _lastSequence;
    private PreviewFrame _latestInfo;
    private byte[]? _latest;

    public PreviewProbe(string mappingName, long length)
    {
        _memory = PreviewMemory.OpenExisting(mappingName, length);
        _reader = new PreviewBufferReader(_memory.Pointer, length);
        _frame = new byte[PreviewBufferLayout.SlotSize(PreviewBufferLayout.DefaultCapacityWidth, PreviewBufferLayout.DefaultCapacityHeight)];
        _windowStart = Stopwatch.GetTimestamp();
        _thread = new Thread(Poll) { IsBackground = true, Name = "Preview probe" };
        _thread.Start();
    }

    public bool ReaderActive => _reader.IsActive;

    /// <summary>The sequence number of the last frame read.</summary>
    public uint LastSequence
    {
        get
        {
            lock (_lock)
            {
                return _lastSequence;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _windowStart = Stopwatch.GetTimestamp();
            _framesRead = _missed = _failed = _late = 0;
            _copyMs = 0;
            _lastArrival = 0;
            _latencies.Clear();
            _intervals.Clear();
        }
    }

    public PreviewProbeStats GetStats()
    {
        lock (_lock)
        {
            var seconds = Stopwatch.GetElapsedTime(_windowStart).TotalSeconds;
            return new PreviewProbeStats(
                seconds,
                _framesRead,
                seconds > 0 ? _framesRead / seconds : 0,
                _missed,
                _failed,
                _late,
                Average(_latencies),
                Percentile(_latencies, 0.95),
                _latencies.Count == 0 ? 0 : _latencies.Max(),
                Average(_intervals),
                Percentile(_intervals, 0.95),
                _intervals.Count == 0 ? 0 : _intervals.Max(),
                _framesRead == 0 ? 0 : _copyMs / _framesRead);
        }
    }

    /// <summary>A copy of the newest frame (tightly packed RGBA), or null before the first one.</summary>
    public SnapshotImage? LatestFrame()
    {
        lock (_lock)
        {
            return _latest is null
                ? null
                : new SnapshotImage(_latestInfo.Width, _latestInfo.Height, _latest.AsSpan(0, _latestInfo.Width * _latestInfo.Height * PreviewBufferLayout.BytesPerPixel).ToArray());
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _thread.Join();
        _memory.Dispose();
    }

    private void Poll()
    {
        var timer = Win32.CreateWaitableTimerExW(0, null, Win32.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Win32.TIMER_ALL_ACCESS);
        try
        {
            while (!_stopping)
            {
                Wait(timer);
                var sequence = _reader.FrameSequence;
                if (sequence == 0 || sequence == _lastSequence)
                {
                    continue;
                }

                var copyStart = Stopwatch.GetTimestamp();
                var ok = _reader.TryReadLatest(_frame, out var info);
                var copyMs = Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds;
                var now = Stopwatch.GetTimestamp();
                lock (_lock)
                {
                    if (!ok)
                    {
                        _failed++;
                        continue;
                    }

                    if (_lastSequence != 0 && info.Sequence > _lastSequence + 1)
                    {
                        _missed += info.Sequence - _lastSequence - 1;
                    }

                    _lastSequence = info.Sequence;
                    _framesRead++;
                    _copyMs += copyMs;
                    _latencies.Add(PreviewClock.AgeMs(info.FrameTimeMs, PreviewClock.NowMs()));
                    if (_lastArrival != 0)
                    {
                        var interval = Stopwatch.GetElapsedTime(_lastArrival, now).TotalMilliseconds;
                        _intervals.Add(interval);
                        if (interval > LateIntervalMs)
                        {
                            _late++;
                        }
                    }

                    _lastArrival = now;
                    var bytes = info.Width * PreviewBufferLayout.BytesPerPixel * info.Height;
                    _latest ??= new byte[_frame.Length];
                    ImageChecks.Pack(_frame, info.Width, info.Height, info.Stride, _latest.AsSpan(0, bytes));
                    _latestInfo = info;
                }
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("probe", "The preview probe stopped.", ex);
        }
        finally
        {
            if (timer != 0)
            {
                Win32.CloseHandle(timer);
            }
        }
    }

    private static void Wait(nint timer)
    {
        if (timer == 0)
        {
            Thread.Sleep(1);
            return;
        }

        var due = -20_000L;
        if (Win32.SetWaitableTimer(timer, &due, 0, 0, 0, false))
        {
            Win32.WaitForSingleObject(timer, Win32.INFINITE);
        }
        else
        {
            Thread.Sleep(1);
        }
    }

    private static double Average(List<double> values) => values.Count == 0 ? 0 : values.Average();

    private static double Percentile(List<double> values, double fraction)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(fraction * sorted.Length) - 1)];
    }
}
