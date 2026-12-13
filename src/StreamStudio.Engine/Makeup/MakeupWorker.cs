using System.Diagnostics;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The thread that finds the faces for one filter, so the graphics thread never waits for it. The graphics thread
/// writes a small picture into <see cref="Input"/> when <see cref="Busy"/> is false and then calls
/// <see cref="Submit"/>; the answer turns up in <see cref="Handoff"/>.
/// </summary>
/// <remarks>
/// The models are loaded on this thread the first time it has something to do, because that takes a moment. If they
/// can't be loaded the worker gives up, says so in the log once and reports <see cref="Failed"/>, and the filter then
/// steps aside and leaves the picture as it is.
/// </remarks>
internal sealed class MakeupWorker : IDisposable
{
    /// <summary>The most pixels along the longer side of the small picture the faces are found in.</summary>
    public const int TapLimit = 960;

    private const string Category = "makeup";
    private const int JoinMilliseconds = 2000;

    // How much of each look's delay goes into the lead the next one is moved on by.
    private const double LeadSettle = 0.4;
    private readonly Func<FaceAnalyser?> _createAnalyser;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Lock _gate = new();
    private Thread? _thread;
    private TapImage? _input;
    private MakeupSettings _settings = MakeupSettings.Neutral;
    private double _capturedAt;
    private int _sourceWidth;
    private int _sourceHeight;
    private int _busy;
    private volatile bool _stop;
    private volatile bool _failed;

    private readonly ThreadPriority _priority;
    private readonly OcclusionWorker? _occlusion;

    /// <param name="priority">Below normal, so looking at faces never takes time from the picture. Tests that time the stop use normal.</param>
    public MakeupWorker(Func<FaceAnalyser?>? createAnalyser = null, ThreadPriority priority = ThreadPriority.BelowNormal)
    {
        _createAnalyser = createAnalyser ?? CreateShared;
        _priority = priority;

        // Only the real models can tell what is covering the face; a filter given its own face finder has nothing to run.
        if (createAnalyser is null)
        {
            _occlusion = new OcclusionWorker(CreateSegmenter);
        }
    }

    /// <summary>Where the finished looks turn up.</summary>
    public FaceHandoff Handoff { get; } = new();

    /// <summary>True while a picture is being looked at, or waiting to be: don't write a new one then.</summary>
    public bool Busy => Volatile.Read(ref _busy) != 0;

    /// <summary>True when the faces can't be found at all (the models didn't load), so nothing more will come.</summary>
    public bool Failed => _failed;

    /// <summary>Where the pictures of what covers the face turn up. Null when the filter was given its own face finder.</summary>
    public OcclusionHandoff? Cover => _occlusion?.Handoff;

    /// <summary>The picture to write the next one into. Only write it while <see cref="Busy"/> is false.</summary>
    public TapImage Input => _input ??= new TapImage(TapLimit, TapLimit);

    /// <summary>Asks for the picture in <see cref="Input"/> to be looked at. Call it from one thread only.</summary>
    public void Submit(MakeupSettings settings, double capturedAt, int sourceWidth, int sourceHeight)
    {
        _settings = settings;
        _capturedAt = capturedAt;
        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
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
                    Name = "StreamStudio makeup",
                    IsBackground = true,
                    Priority = _priority,
                };
                _thread.Start();
            }
        }

        _signal.Release();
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
        _occlusion?.Dispose();
        if (thread is not null && !thread.Join(JoinMilliseconds))
        {
            EngineLog.Current.Warn(Category, "The face thread didn't stop in time; it is left to finish by itself.");
        }
    }

    private static OrtSegmenter? CreateSegmenter()
    {
        var segmenter = FaceModels.GetShared(out _)?.Segmenter;
        return segmenter is null ? null : new OrtSegmenter(segmenter);
    }

    private static FaceAnalyser? CreateShared()
    {
        var models = FaceModels.GetShared(out _);
        return models is null
            ? null
            : new FaceAnalyser(new OrtFaceDetector(models.Detector), new OrtFaceLandmarker(models.Landmarker));
    }

    private void Run()
    {
        try
        {
            var analyser = _createAnalyser();
            if (analyser is null)
            {
                _failed = true;
                EngineLog.Current.Warn(Category, "The makeup filter can't find faces because its models didn't load, so it leaves the picture alone.");
                return;
            }

            var writing = new MaskAtlas();
            var failures = 0;
            var stats = new LookStats();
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
                    var frame = analyser.Analyse(Input, _capturedAt, _sourceWidth, _sourceHeight, _settings, writing);
                    writing = Handoff.Publish(frame, writing);
                    if (frame.Faces.Count > 0)
                    {
                        _occlusion?.Offer(Input, _capturedAt);
                    }
                    else
                    {
                        _occlusion?.Reset();
                    }
                    var delay = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - _capturedAt;
                    stats.Add(frame.Faces.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds, delay);

                    // The next look will take about as long to get here as this one did.
                    analyser.Lead += (delay - analyser.Lead) * LeadSettle;
                }
                catch (Exception ex)
                {
                    // One bad picture shouldn't stop the filter: say so now and then, and start the tracking again.
                    if (failures++ % 100 == 0)
                    {
                        EngineLog.Current.Error(Category, "Looking for faces failed once; the tracking starts again.", ex);
                    }

                    analyser.Reset();
                    writing.Clear();
                    writing = Handoff.Publish(FaceFrame.Empty, writing);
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
            EngineLog.Current.Error(Category, "The face thread stopped.", ex);
        }
    }
}
