using System.Diagnostics;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Holds the newest picture of what is in front of the face between the thread that works it out and the graphics
/// thread that uploads it. Reading copies it, so neither side ever sees the other half-way through writing.
/// </summary>
internal sealed class OcclusionHandoff
{
    private readonly Lock _gate = new();
    private readonly byte[] _map = new byte[OcclusionMap.Size * OcclusionMap.Size];
    private double _at;
    private int _version;

    /// <summary>A new picture, from the picture taken at <paramref name="at"/> (seconds on the stopwatch clock).</summary>
    public void Publish(ReadOnlySpan<byte> map, double at)
    {
        lock (_gate)
        {
            map.CopyTo(_map);
            _at = at;
            _version++;
        }
    }

    /// <summary>Copies the picture into <paramref name="into"/> when there is a newer one than <paramref name="seen"/>.</summary>
    public bool Take(ref int seen, Span<byte> into, out double at)
    {
        lock (_gate)
        {
            at = _at;
            if (_version == seen)
            {
                return false;
            }

            _map.CopyTo(into);
            seen = _version;
            return true;
        }
    }
}

/// <summary>
/// Works out what is covering the face, a few times a second, on its own thread so neither the faces nor the picture
/// wait for it. The face thread offers it each picture; it takes one when it is free and enough time has passed.
/// </summary>
/// <remarks>
/// If the model can't be loaded or fails, it says so in the log once and stops; makeup then simply isn't hidden.
/// </remarks>
internal sealed class OcclusionWorker : IDisposable
{
    private const string Category = "makeup";
    private const int JoinMilliseconds = 2000;

    /// <summary>The least time between two looks, in seconds. The model is the heaviest part of makeup, so it isn't run on every picture.</summary>
    public const double Every = 0.25;

    private readonly Func<ISegmenter?> _create;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Lock _gate = new();
    private readonly float[] _input = new float[OcclusionMap.ModelSize * OcclusionMap.ModelSize * 3];
    private readonly float[] _logits = new float[OcclusionMap.ModelSize * OcclusionMap.ModelSize * OcclusionMap.Classes];
    private readonly float[] _held = new float[OcclusionMap.Size * OcclusionMap.Size];
    private readonly byte[] _map = new byte[OcclusionMap.Size * OcclusionMap.Size];
    private Thread? _thread;
    private double _capturedAt;
    private double _lastAt = double.NegativeInfinity;
    private int _busy;
    private int _resets;
    private int _offeredAfter;
    private volatile bool _stop;
    private volatile bool _failed;

    public OcclusionWorker(Func<ISegmenter?> create)
    {
        _create = create;
    }

    /// <summary>Where the finished pictures turn up.</summary>
    public OcclusionHandoff Handoff { get; } = new();

    /// <summary>True once the model has been found not to work, so nothing more will come.</summary>
    public bool Failed => _failed;

    /// <summary>
    /// Offers the picture taken at <paramref name="capturedAt"/>. It is looked at only when the last look has finished
    /// and was long enough ago. Call it from one thread only.
    /// </summary>
    public void Offer(TapImage image, double capturedAt)
    {
        if (_failed || _stop || Volatile.Read(ref _busy) != 0 || capturedAt - _lastAt < Every)
        {
            return;
        }

        _lastAt = capturedAt;
        OcclusionMap.FillInput(image, _input);
        _capturedAt = capturedAt;
        _offeredAfter = Volatile.Read(ref _resets);
        Volatile.Write(ref _busy, 1);

        lock (_gate)
        {
            if (_stop)
            {
                Volatile.Write(ref _busy, 0);
                return;
            }

            if (_thread is null)
            {
                _thread = new Thread(Run)
                {
                    Name = "StreamStudio makeup cover",
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                };
                _thread.Start();
            }
        }

        _signal.Release();
    }

    /// <summary>
    /// Forgets what was in front of the face, so the next picture starts clear. A look still running from before is
    /// thrown away rather than handed on.
    /// </summary>
    public void Reset()
    {
        _lastAt = double.NegativeInfinity;
        Interlocked.Increment(ref _resets);
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_stop)
            {
                return;
            }

            _stop = true;
            thread = _thread;
        }

        _signal.Release();
        if (thread is not null && !thread.Join(JoinMilliseconds))
        {
            EngineLog.Current.Warn(Category, "The cover thread didn't stop in time; it is left to finish by itself.");
        }
    }

    private void Run()
    {
        try
        {
            var segmenter = _create();
            if (segmenter is null)
            {
                _failed = true;
                return;
            }

            var failures = 0;
            var timing = Stopwatch.StartNew();
            var runs = 0;
            var spent = 0d;
            var heldSince = 0;
            while (true)
            {
                _signal.Wait();
                if (_stop)
                {
                    break;
                }

                try
                {
                    var started = Stopwatch.GetTimestamp();
                    var after = _offeredAfter;
                    if (after != heldSince)
                    {
                        Array.Clear(_held);
                        heldSince = after;
                    }

                    segmenter.Run(_input, _logits);

                    // The faces were lost while it looked, so this answer belongs to before and is dropped.
                    if (Volatile.Read(ref _resets) != after)
                    {
                        continue;
                    }

                    OcclusionMap.Update(_logits, _held, _map);
                    Handoff.Publish(_map, _capturedAt);
                    spent += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (++runs == 200)
                    {
                        EngineLog.Current.Info(Category, $"Hiding makeup behind hands: {runs / timing.Elapsed.TotalSeconds:0.0} looks a second, {spent / runs:0.0} ms each.");
                        runs = 0;
                        spent = 0;
                        timing.Restart();
                    }
                }
                catch (Exception ex)
                {
                    if (failures++ % 100 == 0)
                    {
                        EngineLog.Current.Error(Category, "Working out what covers the face failed once.", ex);
                    }

                    Array.Clear(_held);
                    Array.Clear(_map);
                    Handoff.Publish(_map, _capturedAt);
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The cover thread stopped.", ex);
        }
    }
}
