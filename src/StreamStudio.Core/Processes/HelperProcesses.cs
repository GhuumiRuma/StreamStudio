using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Relay.Native;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Processes;

/// <summary>
/// Every helper program Stream Studio starts (the video engine and the browser helpers it starts, MediaMTX, FFmpeg
/// and the quick tool checks) joins one Windows job that ends them all the moment Stream Studio ends, however it
/// ends. A small marker file (runtime\helpers.json) lists them by id, start time and program, so the next start can
/// end any that survived anyway. OBS and the updater are never part of it: OBS must never be ended by force, and the
/// updater has to outlive Stream Studio.
/// </summary>
public sealed class HelperProcesses : IDisposable
{
    public const string MarkerFileName = "helpers.json";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SweepWait = TimeSpan.FromSeconds(2);

    private readonly JobObject _job = new();
    private readonly AppPaths _paths;
    private readonly ILogger _logger;
    private readonly IProcessInspector _inspector;
    private readonly object _gate = new();
    private readonly Dictionary<int, Entry> _known = [];
    private readonly MarkedProcess? _self;
    private readonly Timer _timer;
    private string? _written;
    private bool _timerRunning;
    private bool _warnedNoJob;
    private bool _disposed;

    public HelperProcesses(AppPaths paths, ILogger<HelperProcesses> logger)
        : this(paths, logger, Win32ProcessInspector.Instance, sweep: true)
    {
    }

    internal HelperProcesses(AppPaths paths, ILogger logger, IProcessInspector inspector, bool sweep)
    {
        _paths = paths;
        _logger = logger;
        _inspector = inspector;
        _self = inspector.Identify(Environment.ProcessId) is { } me ? MarkedProcess.From("Stream Studio", me) : null;
        _timer = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        if (sweep)
        {
            SweepLeftovers();
        }
    }

    public string MarkerPath => Path.Combine(_paths.RuntimeDir, MarkerFileName);

    /// <summary>Stream Studio's own folders: a leftover is only ever ended when its program is inside one of these.</summary>
    public IReadOnlyList<string> OwnFolders
    {
        get
        {
            var folders = new List<string>
            {
                Win32ProcessInspector.LongPath(_paths.ToolsDir),
                Win32ProcessInspector.LongPath(_paths.RuntimeDir),
            };
            foreach (var legacyRoot in _paths.LegacyLocalRoots)
            {
                folders.Add(Win32ProcessInspector.LongPath(Path.Combine(legacyRoot, "tools")));
                folders.Add(Win32ProcessInspector.LongPath(Path.Combine(legacyRoot, "runtime")));
            }

            return folders;
        }
    }

    /// <summary>What the start-up check found (null when it didn't run).</summary>
    public HelperSweepResult? LastSweep { get; private set; }

    /// <summary>How many helper programs (including ones they started) are still running.</summary>
    public int RunningCount
    {
        get
        {
            var inJob = _job.ActiveProcessCount;
            lock (_gate)
            {
                // Normally everything is in the job; this only matters if Windows refused to add one.
                var outside = _known.Values.Count(p => !p.InJob && p.Marked.ToIdentity().IsSameProcessAs(_inspector.Identify(p.Marked.ProcessId)));
                return inJob + outside;
            }
        }
    }

    /// <summary>Ties a helper Stream Studio just started to Stream Studio's lifetime and writes it down.</summary>
    public void Track(Process process, string role)
    {
        ArgumentNullException.ThrowIfNull(process);
        int id;
        try
        {
            if (process.HasExited)
            {
                return;
            }

            id = process.Id;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return;
        }

        bool disposed;
        lock (_gate)
        {
            disposed = _disposed;
        }

        if (disposed)
        {
            // Started while Stream Studio is closing: nothing would end it later, so it ends now.
            _logger.LogInformation("Ended the {Role} (process {Pid}) because Stream Studio is closing.", role, id);
            TryKill(process);
            return;
        }

        var inJob = _job.TryAssign(process);
        if (!inJob && !_warnedNoJob)
        {
            _warnedNoJob = true;
            _logger.LogWarning("Windows didn't let Stream Studio tie the {Role} (process {Pid}) to itself; it is still closed when Stream Studio quits.", role, id);
        }

        var identity = _inspector.Identify(id);
        lock (_gate)
        {
            if (identity is not null)
            {
                _known[id] = new Entry(MarkedProcess.From(role, identity), inJob);
            }

            if (!_timerRunning && !_disposed)
            {
                _timerRunning = true;
                _timer.Change(RefreshInterval, RefreshInterval);
            }
        }

        Refresh();
    }

    /// <summary>Waits until every helper has closed by itself.</summary>
    public async Task<bool> WaitUntilAllClosedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        while (RunningCount > 0)
        {
            if (stopwatch.Elapsed >= timeout)
            {
                return false;
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// The last resort when quitting takes too long: ends every helper that is still running, at once. Only Stream
    /// Studio's own helpers can be in the job, never OBS.
    /// </summary>
    public int EndAll()
    {
        var running = RunningCount;
        if (running == 0)
        {
            return 0;
        }

        _job.TerminateAll();
        List<Entry> outside;
        lock (_gate)
        {
            outside = [.. _known.Values.Where(p => !p.InJob)];
        }

        foreach (var entry in outside)
        {
            _inspector.TryEnd(entry.Marked.ToIdentity(), TimeSpan.FromSeconds(1));
        }

        _logger.LogWarning("Ended {Count} of Stream Studio's helper programs that hadn't closed in time.", running);
        return running;
    }

    /// <summary>Called when Stream Studio quits cleanly: when nothing is left running, the marker goes.</summary>
    public bool CompleteQuit()
    {
        lock (_gate)
        {
            _timerRunning = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (RunningCount > 0)
        {
            Refresh();
            return false;
        }

        lock (_gate)
        {
            _known.Clear();
            DeleteMarker();
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timerRunning = false;
        }

        _timer.Dispose();

        // Closing the job ends anything still in it (that's the point of the job).
        _job.Dispose();
    }

    internal void Refresh()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                var members = new List<MarkedProcess>();
                var seen = new HashSet<int>();
                foreach (var id in _job.ProcessIds)
                {
                    seen.Add(id);
                    var now = _inspector.Identify(id);
                    if (now is null)
                    {
                        continue;
                    }

                    if (_known.TryGetValue(id, out var known) && known.Marked.ToIdentity().IsSameProcessAs(now))
                    {
                        members.Add(known.Marked);
                    }
                    else
                    {
                        // Started by a helper (the video engine's browser helpers, for example).
                        var marked = MarkedProcess.From(Path.GetFileName(now.ExecutablePath), now);
                        _known[id] = new Entry(marked, InJob: true);
                        members.Add(marked);
                    }
                }

                foreach (var (id, entry) in _known.ToList())
                {
                    if (seen.Contains(id))
                    {
                        continue;
                    }

                    if (!entry.InJob && entry.Marked.ToIdentity().IsSameProcessAs(_inspector.Identify(id)))
                    {
                        members.Add(entry.Marked);
                    }
                    else
                    {
                        _known.Remove(id);
                    }
                }

                // Only programs in Stream Studio's own folders could ever be ended by the next start, so only they are listed.
                var own = OwnFolders;
                members.RemoveAll(m => !own.Any(folder => ProcessIdentity.IsUnder(m.ExecutablePath, folder)));
                if (members.Count == 0)
                {
                    DeleteMarker();
                    return;
                }

                var json = JsonSerializer.Serialize(new HelperMarker(_self, members), StudioJson.File);
                if (json == _written)
                {
                    return;
                }

                Directory.CreateDirectory(_paths.RuntimeDir);
                var temp = MarkerPath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, MarkerPath, overwrite: true);
                _written = json;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Couldn't update the list of Stream Studio's helper programs.");
        }
    }

    private void DeleteMarker()
    {
        try
        {
            File.Delete(MarkerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Couldn't remove the list of Stream Studio's helper programs.");
        }

        _written = null;
    }

    private void SweepLeftovers()
    {
        HelperMarker? marker;
        try
        {
            if (!File.Exists(MarkerPath))
            {
                return;
            }

            marker = JsonSerializer.Deserialize<HelperMarker>(File.ReadAllText(MarkerPath), StudioJson.File);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _logger.LogDebug(ex, "The list of helper programs from the last run couldn't be read, so it was ignored.");
            marker = null;
        }

        var result = HelperSweep.Run(marker, _inspector, OwnFolders, SweepWait);
        LastSweep = result;
        foreach (var ended in result.Ended)
        {
            _logger.LogInformation("Closed a {Role} (process {Pid}) that an earlier Stream Studio left running.", ended.Role, ended.ProcessId);
        }

        foreach (var failed in result.CouldNotEnd)
        {
            _logger.LogWarning("A {Role} (process {Pid}) that an earlier Stream Studio left running couldn't be closed.", failed.Role, failed.ProcessId);
        }

        if (result.Outcome != HelperSweepOutcome.OwnerStillRunning)
        {
            lock (_gate)
            {
                DeleteMarker();
            }
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    private sealed record Entry(MarkedProcess Marked, bool InJob);
}
