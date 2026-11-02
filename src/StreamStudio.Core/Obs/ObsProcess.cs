using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Obs;

/// <summary>An OBS install on this PC.</summary>
/// <param name="Folder">The install folder (the one containing bin\64bit\obs64.exe).</param>
/// <param name="Portable">OBS keeps its settings next to itself (portable_mode.txt) instead of in %APPDATA%.</param>
public sealed record ObsInstall(string Folder, string ExePath, bool Portable)
{
    public string WorkingDirectory => Path.GetDirectoryName(ExePath)!;

    /// <summary>Where this OBS keeps its settings (global.ini, profiles, scene collections).</summary>
    public string ConfigRoot(string appDataFolder) =>
        Portable ? Path.Combine(Folder, "config", "obs-studio") : Path.Combine(appDataFolder, "obs-studio");
}

public enum ObsProcessState
{
    /// <summary>Stream Studio can't find OBS on this PC.</summary>
    NotFound,
    NotRunning,
    Running,
}

/// <param name="Activity">What Stream Studio is doing with OBS right now ("Closing OBS…"), or null.</param>
/// <param name="Problem">Why OBS can't be found or managed, in plain words, or null.</param>
public sealed record ObsProcessStatus(ObsProcessState State, ObsInstall? Install, bool WindowVisible, string? Activity, string? Problem)
{
    public static ObsProcessStatus Unknown { get; } = new(ObsProcessState.NotRunning, null, false, null, null);

    public bool IsRunning => State == ObsProcessState.Running;

    public bool Busy => Activity is not null;
}

public sealed record ObsActionResult(bool Ok, string Message)
{
    public static ObsActionResult Success(string message) => new(true, message);

    public static ObsActionResult Failure(string message) => new(false, message);
}

public enum ObsQuitOutcome
{
    /// <summary>No OBS that Stream Studio opened is running (or Settings say to leave it open, or OBS is on another computer).</summary>
    NothingToClose,

    /// <summary>The OBS that Stream Studio opened has closed.</summary>
    Closed,

    /// <summary>OBS was asked to close and is still finishing by itself.</summary>
    StillClosing,

    /// <summary>OBS was left open; <see cref="ObsQuitResult.Message"/> says why, in plain words.</summary>
    LeftOpen,
}

public sealed record ObsQuitResult(ObsQuitOutcome Outcome, string? Message = null)
{
    public static ObsQuitResult NothingToClose { get; } = new(ObsQuitOutcome.NothingToClose);
}

/// <summary>OBS in the background: find it, open it (minimized to the tray), show it, and close or restart it gracefully.</summary>
public interface IObsProcess
{
    ObsProcessStatus Status { get; }

    event EventHandler? StatusChanged;

    /// <summary>Checks now whether OBS is open. Cheap; call it when a page opens.</summary>
    ObsProcessStatus Refresh();

    /// <summary>
    /// Keeps <see cref="Status"/> fresh while the returned handle is alive, so a page notices when OBS is opened, closed,
    /// shown or hidden outside Stream Studio. Checks every couple of seconds while Stream Studio's window can be seen,
    /// and never talks to OBS. Dispose the handle when the page closes.
    /// </summary>
    IDisposable Watch() => NoWatch.Instance;

    /// <summary>
    /// The folder where this PC's OBS keeps its settings (global.ini, profiles), or null when OBS can't be found.
    /// Test copies of Stream Studio (STREAMSTUDIO_DATA_ROOT) only ever get a portable OBS's folder.
    /// </summary>
    string? FindConfigFolder();

    Task<ObsActionResult> StartAsync(bool minimized = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens OBS in the tray when it's closed and waits until Stream Studio is connected to it (the "Start OBS" button).
    /// <see cref="ObsProcessStatus.Activity"/> says what's happening meanwhile.
    /// </summary>
    Task<ObsActionResult> StartAndConnectAsync(CancellationToken cancellationToken = default) => StartAsync(true, cancellationToken);

    /// <summary>Brings OBS's window to the front (from the tray too), opening OBS if it isn't running.</summary>
    Task<ObsActionResult> ShowAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes OBS the normal way (never forcefully) and opens it again. Refuses while OBS streams or records.</summary>
    Task<ObsActionResult> RestartAsync(CancellationToken cancellationToken = default);

    /// <summary>Plain-language reason OBS mustn't be closed right now (streaming, recording, …), or null when it's safe.</summary>
    Task<string?> WhyNotSafeToCloseAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes OBS gracefully (if it's open), runs <paramref name="work"/> while it's closed, then opens OBS again the way it was
    /// (in the tray or on screen) and waits for it to reconnect. OBS is reopened even when the work fails.
    /// </summary>
    Task<ObsActionResult> RunWithObsClosedAsync(Func<CancellationToken, Task<string>> work, IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Quitting: closes the OBS that Stream Studio opened itself (also after "Restart OBS" and the other buttons that
    /// reopen it), the normal way, when Settings say to. Never an OBS she opened herself, never OBS on another computer,
    /// and never by force: while OBS streams, records or waits for an answer it stays open and the result says why.
    /// Waits up to <paramref name="wait"/> for OBS to finish closing.
    /// </summary>
    Task<ObsQuitResult> CloseOwnedForQuitAsync(TimeSpan wait, CancellationToken cancellationToken = default) => Task.FromResult(ObsQuitResult.NothingToClose);
}

file sealed class NoWatch : IDisposable
{
    public static readonly NoWatch Instance = new();

    public void Dispose()
    {
    }
}

/// <summary>A top-level OBS window.</summary>
internal sealed record ObsWindow(nint Handle, int ProcessId, string Title, bool Visible, bool Minimized);

/// <summary>The operating-system side of <see cref="ObsProcessManager"/> (processes, windows, registry), so the logic can be tested.</summary>
internal interface IObsProcessHost
{
    string? ReadRegistryInstallFolder();

    string ProgramFilesFolder { get; }

    string AppDataFolder { get; }

    bool FileExists(string path);

    string? GetEnvironmentVariable(string name);

    /// <summary>Process ids of running programs whose full path is <paramref name="exePath"/>.</summary>
    IReadOnlyList<int> FindProcesses(string exePath);

    int Start(string exePath, string workingDirectory, IReadOnlyList<string> arguments);

    bool IsRunning(int processId);

    /// <summary>Exactly which process this is right now (id, start time, program), or null when it isn't running.</summary>
    ProcessIdentity? Identify(int processId);

    /// <summary>OBS's main window ("OBS 29.1.3 - Profile: … - Scenes: …"), visible or hidden in the tray.</summary>
    ObsWindow? FindMainWindow(int processId);

    /// <summary>Restores and focuses a window.</summary>
    bool BringToFront(ObsWindow window);

    /// <summary>Clicks OBS's tray icon (shows OBS when it's hidden in the tray).</summary>
    bool ClickTrayIcon(int processId);

    /// <summary>Asks the window to close, like clicking its X. OBS then shuts down normally.</summary>
    bool RequestClose(ObsWindow window);

    /// <summary>
    /// The window OBS is waiting on when something blocks its main window (a message such as "Authentication Failure",
    /// or a dialog such as Settings), or null when nothing does. While it's blocked, OBS ignores being asked to close.
    /// Returns the main window itself when it's blocked but the window it waits on can't be found.
    /// </summary>
    ObsWindow? FindBlockingWindow(ObsWindow mainWindow);
}

internal sealed class ObsProcessManager : IObsProcess
{
    internal const string ExtraArgsVariable = "STREAMSTUDIO_OBS_EXTRA_ARGS";
    internal static readonly string[] PortableMarkers = ["portable_mode.txt", "obs_portable_mode.txt", "portable_mode", "obs_portable_mode"];

    private readonly IObsProcessHost _host;
    private readonly ISettingsService _settings;
    private readonly IObsConnection _obs;
    private readonly IObsController _controller;
    private readonly IRelayEngine _relay;
    private readonly TimeProvider _time;
    private readonly ILogger<ObsProcessManager> _logger;
    private readonly IAppVisibility _visibility;
    private readonly IObsOwnership _ownership;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusLock = new();
    private ObsProcessStatus _status = ObsProcessStatus.Unknown;
    private string? _activity;
    private ITimer? _watchTimer;
    private int _watchers;
    private int _watchChecking;

    public ObsProcessManager(IObsProcessHost host, ISettingsService settings, IObsConnection obs, IObsController controller, IRelayEngine relay, TimeProvider time, ILogger<ObsProcessManager> logger, IAppVisibility? visibility = null, IObsOwnership? ownership = null)
    {
        _host = host;
        _settings = settings;
        _obs = obs;
        _controller = controller;
        _relay = relay;
        _time = time;
        _logger = logger;
        _visibility = visibility ?? new AlwaysVisible();
        _ownership = ownership ?? new InMemoryObsOwnership();
    }

    /// <summary>How often <see cref="Watch"/> checks whether OBS is open.</summary>
    internal static TimeSpan WatchInterval { get; set; } = TimeSpan.FromSeconds(2);

    internal static TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(45);

    internal static TimeSpan ReconnectTimeout { get; set; } = TimeSpan.FromSeconds(90);

    internal static TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long after asking OBS to close a message it shows counts as the reason it hasn't closed.</summary>
    internal static TimeSpan BlockedGrace { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Quitting right after "End stream and quit": how long OBS gets to finish stopping its stream.</summary>
    internal static TimeSpan QuitStreamSettle { get; set; } = TimeSpan.FromSeconds(2);

    public ObsProcessStatus Status { get { lock (_statusLock) return _status; } }

    public event EventHandler? StatusChanged;

    /// <summary>
    /// Finds OBS: the folder chosen in Settings, else the installer's registry entry, else Program Files.
    /// Test and portable runs of Stream Studio (STREAMSTUDIO_DATA_ROOT) only ever use the folder from Settings.
    /// </summary>
    internal ObsInstall? Locate(out string? problem)
    {
        problem = null;
        var configured = _settings.Current.Obs.ObsPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var install = FromPath(configured.Trim());
            if (install is null) problem = "There's no OBS in the folder chosen in Settings. Choose the folder OBS is installed in.";
            return install;
        }

        if (!string.IsNullOrWhiteSpace(_host.GetEnvironmentVariable(AppPaths.DataRootVariable)))
        {
            problem = "This copy of Stream Studio only uses the OBS folder chosen in Settings.";
            return null;
        }

        string? registry = null;
        try
        {
            registry = _host.ReadRegistryInstallFolder();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't read OBS's install folder from the registry.");
        }

        var found = (string.IsNullOrWhiteSpace(registry) ? null : FromFolder(registry.Trim()))
            ?? FromFolder(Path.Combine(_host.ProgramFilesFolder, "obs-studio"));
        if (found is null) problem = "Stream Studio can't find OBS on this PC. Install OBS from obsproject.com, or choose its folder in Settings.";
        return found;
    }

    /// <summary>An install folder, or the path of obs64.exe itself.</summary>
    internal ObsInstall? FromPath(string path)
    {
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!_host.FileExists(path)) return null;
            var bin = Path.GetDirectoryName(path)!;
            var folder = string.Equals(Path.GetFileName(bin), "64bit", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(bin) is { } binParent && string.Equals(Path.GetFileName(binParent), "bin", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(binParent)!
                : bin;
            return new ObsInstall(folder, path, IsPortable(folder));
        }

        return FromFolder(path);
    }

    private ObsInstall? FromFolder(string folder)
    {
        folder = folder.TrimEnd('\\', '/');
        var exe = Path.Combine(folder, "bin", "64bit", "obs64.exe");
        return _host.FileExists(exe) ? new ObsInstall(folder, exe, IsPortable(folder)) : null;
    }

    private bool IsPortable(string folder) => PortableMarkers.Any(marker => _host.FileExists(Path.Combine(folder, marker)));

    public string? FindConfigFolder()
    {
        var install = Locate(out _);
        if (install is null) return null;
        if (!install.Portable && !string.IsNullOrWhiteSpace(_host.GetEnvironmentVariable(AppPaths.DataRootVariable))) return null;
        return install.ConfigRoot(_host.AppDataFolder);
    }

    public ObsProcessStatus Refresh()
    {
        ObsProcessStatus next;
        try
        {
            var install = Locate(out var problem);
            if (install is null)
            {
                next = new ObsProcessStatus(ObsProcessState.NotFound, null, false, _activity, problem);
            }
            else
            {
                var pids = _host.FindProcesses(install.ExePath);
                var window = pids.Count > 0 ? _host.FindMainWindow(pids[0]) : null;
                next = new ObsProcessStatus(pids.Count > 0 ? ObsProcessState.Running : ObsProcessState.NotRunning, install, window is { Visible: true }, _activity, null);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't check whether OBS is open.");
            next = Status with { Activity = _activity };
        }

        bool changed;
        lock (_statusLock)
        {
            changed = _status != next;
            _status = next;
        }

        if (changed) RaiseStatusChanged();
        return next;
    }

    public IDisposable Watch()
    {
        lock (_statusLock)
        {
            if (_watchers++ == 0) _watchTimer = _time.CreateTimer(_ => CheckWhileWatched(), null, WatchInterval, WatchInterval);
        }

        return new Watcher(this);
    }

    private void Unwatch()
    {
        ITimer? stop = null;
        lock (_statusLock)
        {
            if (_watchers > 0 && --_watchers == 0)
            {
                stop = _watchTimer;
                _watchTimer = null;
            }
        }

        stop?.Dispose();
    }

    private void CheckWhileWatched()
    {
        // Nobody can see the page while Stream Studio is minimized or in the tray, so there's nothing to keep fresh.
        if (!_visibility.IsVisible || Interlocked.Exchange(ref _watchChecking, 1) == 1) return;
        try
        {
            Refresh();
        }
        finally
        {
            Volatile.Write(ref _watchChecking, 0);
        }
    }

    private sealed class Watcher(ObsProcessManager owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Unwatch();
        }
    }

    public async Task<ObsActionResult> StartAsync(bool minimized = true, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return StartCore(minimized);
        }
        finally
        {
            _gate.Release();
            Refresh();
        }
    }

    /// <param name="owned">
    /// Whether the OBS this starts counts as one Stream Studio opened (closed when Stream Studio quits). True for a fresh
    /// start; reopening after a restart keeps whatever the closed OBS was, so an OBS she opened herself stays hers.
    /// </param>
    private ObsActionResult StartCore(bool minimized, bool owned = true)
    {
        if (UsesBuiltInEngine) return ObsActionResult.Failure(BuiltInEngineMessage);
        if (!IsLocalObs()) return ObsActionResult.Failure(RemoteObsMessage);
        var install = Locate(out var problem);
        if (install is null) return ObsActionResult.Failure(problem ?? "Stream Studio can't find OBS on this PC.");
        if (_host.FindProcesses(install.ExePath).Count > 0) return ObsActionResult.Success("OBS is already open.");
        var arguments = new List<string>();
        if (minimized) arguments.Add("--minimize-to-tray");
        arguments.AddRange(ExtraArguments());
        try
        {
            var pid = _host.Start(install.ExePath, install.WorkingDirectory, arguments);
            _logger.LogInformation("Started OBS (process {ProcessId}).", pid);
            if (owned) RememberOwned(pid);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't start OBS.");
            return ObsActionResult.Failure("OBS didn't start. Try opening it from the Start menu.");
        }

        return ObsActionResult.Success(minimized
            ? "OBS is starting in the background. Its icon is in the tray, next to the clock."
            : "OBS is starting.");
    }

    public async Task<ObsActionResult> StartAndConnectAsync(CancellationToken cancellationToken = default)
    {
        if (UsesBuiltInEngine) return ObsActionResult.Failure(BuiltInEngineMessage);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_obs.IsConnected) return ObsActionResult.Success("OBS is ready.");
            return await ReopenAsync(false, null, cancellationToken, "OBS is open, but Stream Studio hasn't connected to it yet. It keeps trying in the background.") is { } failure
                ? failure
                : ObsActionResult.Success("OBS is ready.");
        }
        finally
        {
            SetActivity(null);
            _gate.Release();
            Refresh();
        }
    }

    private IEnumerable<string> ExtraArguments() =>
        (_host.GetEnvironmentVariable(ExtraArgsVariable) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<ObsActionResult> ShowAsync(CancellationToken cancellationToken = default)
    {
        if (UsesBuiltInEngine) return ObsActionResult.Failure(BuiltInEngineMessage);
        if (!IsLocalObs()) return ObsActionResult.Failure(RemoteObsMessage);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var install = Locate(out var problem);
            if (install is null) return ObsActionResult.Failure(problem ?? "Stream Studio can't find OBS on this PC.");
            var pids = _host.FindProcesses(install.ExePath);
            if (pids.Count == 0) return StartCore(minimized: false);
            var window = _host.FindMainWindow(pids[0]);
            if (window is null) return ObsActionResult.Failure("OBS is still starting. Try again in a moment.");
            if (!window.Visible && _host.ClickTrayIcon(pids[0]))
            {
                // OBS shows itself from the tray; wait for its window, then bring it forward.
                for (var i = 0; i < 10; i++)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _time, cancellationToken).ConfigureAwait(false);
                    if (_host.FindMainWindow(pids[0]) is { Visible: true } shown)
                    {
                        _host.BringToFront(shown);
                        return ObsActionResult.Success("OBS is on screen.");
                    }
                }
            }

            return _host.BringToFront(_host.FindMainWindow(pids[0]) ?? window)
                ? ObsActionResult.Success("OBS is on screen.")
                : ObsActionResult.Failure("Stream Studio couldn't bring OBS to the front. Click OBS's icon in the taskbar or the tray.");
        }
        finally
        {
            _gate.Release();
            Refresh();
        }
    }

    public async Task<string?> WhyNotSafeToCloseAsync(CancellationToken cancellationToken = default)
    {
        if (UsesBuiltInEngine) return BuiltInEngineMessage;
        if (!IsLocalObs()) return "Stream Studio is connected to OBS on another computer, so it can't close or restart it.";
        if (_relay.Status.Phase == RelayPhase.Live) return "OBS is sending your stream right now. Stop streaming first.";
        return await CheckOutputsAsync(cancellationToken).ConfigureAwait(false) switch
        {
            ObsOutputs.NotConnected => "Stream Studio can't check whether OBS is streaming or recording, because it isn't connected to OBS. Close OBS yourself, then try again.",
            ObsOutputs.Unknown => "Stream Studio couldn't check whether OBS is streaming or recording. Try again in a moment.",
            ObsOutputs.Streaming => "OBS is streaming. Stop streaming first.",
            ObsOutputs.Recording => "OBS is recording. Stop recording first.",
            ObsOutputs.ReplayBuffer => "OBS's replay buffer is running. Stop it first.",
            ObsOutputs.VirtualCamera => "OBS's virtual camera is on. Stop it first.",
            _ => null,
        };
    }

    private enum ObsOutputs
    {
        Idle,
        NotConnected,
        Unknown,
        Streaming,
        Recording,
        ReplayBuffer,
        VirtualCamera,
    }

    /// <summary>Asks OBS whether it is streaming, recording, keeping a replay buffer or running its virtual camera.</summary>
    private async Task<ObsOutputs> CheckOutputsAsync(CancellationToken cancellationToken)
    {
        if (!_obs.IsConnected) return ObsOutputs.NotConnected;

        IReadOnlyList<ObsBatchResult> results;
        try
        {
            results = await _obs.RequestBatchAsync(
                [new("GetStreamStatus", null), new("GetRecordStatus", null), new("GetReplayBufferStatus", null), new("GetVirtualCamStatus", null)],
                false,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Couldn't check OBS's outputs.");
            return ObsOutputs.Unknown;
        }

        if (results.Count < 2 || (!results[0].Success && !results[1].Success)) return ObsOutputs.Unknown;
        if (Active(0)) return ObsOutputs.Streaming;
        if (Active(1)) return ObsOutputs.Recording;
        if (Active(2)) return ObsOutputs.ReplayBuffer;
        if (Active(3)) return ObsOutputs.VirtualCamera;
        return ObsOutputs.Idle;

        bool Active(int index) => index < results.Count && results[index].Success && ObsSources.ReadBool(results[index].ResponseData, "outputActive") == true;
    }

    public async Task<ObsActionResult> RestartAsync(CancellationToken cancellationToken = default)
    {
        if (UsesBuiltInEngine) return ObsActionResult.Failure(BuiltInEngineMessage);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var install = Locate(out var problem);
            if (install is null) return ObsActionResult.Failure(problem ?? "Stream Studio can't find OBS on this PC.");
            var pids = _host.FindProcesses(install.ExePath);
            if (pids.Count == 0) return StartCore(minimized: true);
            var owned = OwnsAnyOf(pids);
            var (closed, wasVisible) = await CloseCoreAsync(install, cancellationToken).ConfigureAwait(false);
            if (!closed.Ok) return closed;
            return await ReopenAsync(wasVisible, null, cancellationToken, owned: owned).ConfigureAwait(false) is { } failure
                ? failure
                : ObsActionResult.Success("OBS restarted.");
        }
        finally
        {
            SetActivity(null);
            _gate.Release();
            Refresh();
        }
    }

    public async Task<ObsActionResult> RunWithObsClosedAsync(Func<CancellationToken, Task<string>> work, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (UsesBuiltInEngine) return ObsActionResult.Failure(BuiltInEngineMessage);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var install = Locate(out var problem);
            if (install is null) return ObsActionResult.Failure(problem ?? "Stream Studio can't find OBS on this PC.");
            var pids = _host.FindProcesses(install.ExePath);
            var wasRunning = pids.Count > 0;
            var owned = wasRunning && OwnsAnyOf(pids);
            var wasVisible = false;
            if (wasRunning)
            {
                progress?.Report("Closing OBS…");
                var (closed, visible) = await CloseCoreAsync(install, cancellationToken).ConfigureAwait(false);
                if (!closed.Ok) return closed;
                wasVisible = visible;
            }

            string message;
            ObsActionResult? failed = null;
            try
            {
                SetActivity("Changing OBS's settings…");
                progress?.Report("Changing OBS's settings…");
                message = await work(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Changing OBS's files failed.");
                message = string.Empty;
                failed = ObsActionResult.Failure(ex is InvalidOperationException or IOException or UnauthorizedAccessException
                    ? ex.Message
                    : "Stream Studio couldn't change OBS's settings. Nothing else was changed.");
            }

            if (wasRunning)
            {
                progress?.Report("Opening OBS again…");
                if (await ReopenAsync(wasVisible, progress, CancellationToken.None, owned: owned).ConfigureAwait(false) is { } reopenFailure)
                {
                    return failed ?? ObsActionResult.Failure(message + " " + reopenFailure.Message);
                }
            }

            return failed ?? ObsActionResult.Success(message);
        }
        finally
        {
            SetActivity(null);
            _gate.Release();
            Refresh();
        }
    }

    /// <summary>Closes OBS like clicking its X and waits for it to exit. Never forces it.</summary>
    private async Task<(ObsActionResult Result, bool WasVisible)> CloseCoreAsync(ObsInstall install, CancellationToken cancellationToken)
    {
        var pids = _host.FindProcesses(install.ExePath);
        if (pids.Count == 0) return (ObsActionResult.Success("OBS is closed."), false);
        if (pids.Count > 1) return (ObsActionResult.Failure("More than one copy of OBS is open. Close the extra one, then try again."), false);
        if (await WhyNotSafeToCloseAsync(cancellationToken).ConfigureAwait(false) is { } reason) return (ObsActionResult.Failure(reason), false);

        var pid = pids[0];
        var window = _host.FindMainWindow(pid);
        if (window is null) return (ObsActionResult.Failure("OBS is still starting. Try again in a moment."), false);

        // OBS ignores being asked to close while a message or dialog is waiting for an answer, so say so straight away.
        if (_host.FindBlockingWindow(window) is { } blocker) return (Blocked(window, blocker), window.Visible);
        SetActivity("Closing OBS…");
        if (!_host.RequestClose(window)) return (ObsActionResult.Failure("Stream Studio couldn't ask OBS to close. Close OBS yourself, then try again."), window.Visible);
        _logger.LogInformation("Asked OBS (process {ProcessId}) to close.", pid);

        var askedAt = _time.GetUtcNow();
        var deadline = askedAt + CloseTimeout;
        while (_host.IsRunning(pid))
        {
            var now = _time.GetUtcNow();
            if (now - askedAt >= BlockedGrace && _host.FindMainWindow(pid) is { } current && _host.FindBlockingWindow(current) is { } late)
            {
                return (Blocked(current, late), window.Visible);
            }

            if (now >= deadline)
            {
                if (_host.FindMainWindow(pid) is { } stillOpen) ShowMainWindow(stillOpen);
                return (ObsActionResult.Failure("OBS hasn't closed. It may be asking you something, so have a look at OBS. Nothing was changed."), window.Visible);
            }

            await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }

        // The old connection can take a moment to notice OBS has gone. Drop it, so reopening waits for the new OBS.
        var dropBy = _time.GetUtcNow() + TimeSpan.FromSeconds(3);
        while (_obs.IsConnected && _time.GetUtcNow() < dropBy) await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        if (_obs.IsConnected) await _controller.DisconnectAsync().ConfigureAwait(false);

        return (ObsActionResult.Success("OBS is closed."), window.Visible);
    }

    /// <summary>Brings the window OBS is waiting on to the front and says what to do about it.</summary>
    private ObsActionResult Blocked(ObsWindow main, ObsWindow blocker)
    {
        _logger.LogInformation("OBS (process {ProcessId}) can't close while \"{Title}\" is open.", main.ProcessId, blocker.Title);
        if (blocker.Handle == main.Handle)
        {
            ShowMainWindow(main);
            return ObsActionResult.Failure("OBS has a window open that's waiting for you, so it can't close yet. Have a look at OBS, answer or close that window, then try again. Nothing was changed.");
        }

        _host.BringToFront(blocker);
        return ObsActionResult.Failure(string.IsNullOrWhiteSpace(blocker.Title)
            ? "OBS has a window open that's waiting for you, so it can't close yet. Click OK or close that window in OBS, then try again. Nothing was changed."
            : $"OBS is showing “{blocker.Title.Trim()}”, so it can't close yet. Click OK or close that window in OBS, then try again. Nothing was changed.");
    }

    /// <summary>Puts OBS's main window on screen the way OBS does it: from the tray when it's hidden there.</summary>
    private void ShowMainWindow(ObsWindow window)
    {
        if (window.Visible || !_host.ClickTrayIcon(window.ProcessId)) _host.BringToFront(window);
    }

    /// <summary>Opens OBS again (in the tray unless it was on screen) and waits until Stream Studio is connected. Returns a failure, or null.</summary>
    private async Task<ObsActionResult?> ReopenAsync(bool visible, IProgress<string>? progress, CancellationToken cancellationToken, string? timeoutMessage = null, bool owned = true)
    {
        SetActivity("Opening OBS…");
        var started = StartCore(minimized: !visible, owned);
        if (!started.Ok) return started;

        SetActivity("Waiting for OBS to connect…");
        progress?.Report("Waiting for OBS to connect…");
        var deadline = _time.GetUtcNow() + ReconnectTimeout;
        var nextConnect = _time.GetUtcNow() + TimeSpan.FromSeconds(2);
        while (!_obs.IsConnected)
        {
            if (_time.GetUtcNow() >= deadline) return ObsActionResult.Failure(timeoutMessage ?? "OBS is open again, but Stream Studio hasn't reconnected yet. It keeps trying in the background.");
            if (_time.GetUtcNow() >= nextConnect)
            {
                nextConnect = _time.GetUtcNow() + TimeSpan.FromSeconds(3);
                try
                {
                    await _obs.ConnectQuietlyAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Reconnecting to OBS failed; retrying.");
                }

                continue;
            }

            await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    public async Task<ObsQuitResult> CloseOwnedForQuitAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        var owned = _ownership.Owned;
        if (owned is null || UsesBuiltInEngine || !IsLocalObs()) return ObsQuitResult.NothingToClose;
        if (!_settings.Current.Obs.CloseObsOnQuit)
        {
            _logger.LogInformation("Left OBS open when quitting, as Settings say.");
            return ObsQuitResult.NothingToClose;
        }

        var deadline = _time.GetUtcNow() + wait;
        if (!await _gate.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            return LeftOpen("Stream Studio was still changing OBS, so it left OBS open. Close OBS yourself once it's done.");
        }

        try
        {
            var pid = owned.ProcessId;
            if (!StillRunning(owned))
            {
                // OBS has closed since, or Windows gave its process id to another program: nothing of Stream Studio's is open.
                _ownership.Remember(null);
                return ObsQuitResult.NothingToClose;
            }

            var window = _host.FindMainWindow(pid);
            if (window is null) return LeftOpen("OBS was still starting, so Stream Studio left it open. Close OBS yourself once it has opened.");

            // Right after "End stream and quit", OBS can take a moment to finish stopping its stream.
            var outputs = await CheckOutputsAsync(cancellationToken).ConfigureAwait(false);
            var settleBy = _time.GetUtcNow() + QuitStreamSettle;
            while (outputs == ObsOutputs.Streaming && _time.GetUtcNow() < settleBy)
            {
                await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
                outputs = await CheckOutputsAsync(cancellationToken).ConfigureAwait(false);
            }

            var busy = outputs switch
            {
                ObsOutputs.NotConnected or ObsOutputs.Unknown => "Stream Studio couldn't check whether OBS is streaming or recording, so it left OBS open. Close OBS yourself when you're done with it.",
                ObsOutputs.Streaming => "OBS is still streaming, so Stream Studio left it open. Stop streaming in OBS, then close OBS.",
                ObsOutputs.Recording => "OBS is still recording, so Stream Studio left it open. Stop recording in OBS, then close OBS.",
                ObsOutputs.ReplayBuffer => "OBS's replay buffer is still on, so Stream Studio left OBS open. Stop it in OBS, then close OBS.",
                ObsOutputs.VirtualCamera => "OBS's virtual camera is still on, so Stream Studio left OBS open. Turn it off in OBS, then close OBS.",
                _ => null,
            };
            if (busy is not null) return LeftOpen(busy);

            // OBS ignores being asked to close while a message or dialog is waiting for an answer.
            if (_host.FindBlockingWindow(window) is { } blocker) return LeftOpen(BlockedForQuit(window, blocker));
            if (!_host.RequestClose(window)) return LeftOpen("Stream Studio couldn't ask OBS to close, so it's still open. Close OBS yourself.");
            _logger.LogInformation("Asked the OBS that Stream Studio opened (process {ProcessId}) to close.", pid);

            var askedAt = _time.GetUtcNow();
            while (StillRunning(owned))
            {
                var now = _time.GetUtcNow();
                if (now - askedAt >= BlockedGrace && _host.FindMainWindow(pid) is { } current && _host.FindBlockingWindow(current) is { } late)
                {
                    return LeftOpen(BlockedForQuit(current, late));
                }

                if (now >= deadline)
                {
                    _logger.LogInformation("OBS (process {ProcessId}) is still closing by itself.", pid);
                    return new ObsQuitResult(ObsQuitOutcome.StillClosing);
                }

                await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
            }

            _ownership.Remember(null);
            _logger.LogInformation("The OBS that Stream Studio opened (process {ProcessId}) has closed.", pid);
            return new ObsQuitResult(ObsQuitOutcome.Closed);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ObsQuitResult LeftOpen(string message)
    {
        _logger.LogInformation("Left the OBS that Stream Studio opened running: {Reason}", message);
        return new ObsQuitResult(ObsQuitOutcome.LeftOpen, message);
    }

    /// <summary>Brings the window OBS is waiting on to the front, so she sees why OBS is still open.</summary>
    private string BlockedForQuit(ObsWindow main, ObsWindow blocker)
    {
        _logger.LogInformation("OBS (process {ProcessId}) can't close while \"{Title}\" is open.", main.ProcessId, blocker.Title);
        if (blocker.Handle == main.Handle)
        {
            ShowMainWindow(main);
        }
        else
        {
            _host.BringToFront(blocker);
        }

        return blocker.Handle == main.Handle || string.IsNullOrWhiteSpace(blocker.Title)
            ? "OBS has a window open that's waiting for you, so Stream Studio left it open. Answer it in OBS, then close OBS."
            : $"OBS is showing “{blocker.Title.Trim()}”, so Stream Studio left it open. Answer it in OBS, then close OBS.";
    }

    private void RememberOwned(int processId)
    {
        if (SafeIdentify(processId) is { } identity)
        {
            _ownership.Remember(identity);
        }
        else
        {
            _logger.LogDebug("Couldn't note which OBS Stream Studio opened (process {ProcessId}), so quitting leaves it open.", processId);
        }
    }

    /// <summary>Whether one of these OBS processes is exactly the one Stream Studio opened.</summary>
    private bool OwnsAnyOf(IReadOnlyList<int> processIds) =>
        _ownership.Owned is { } owned && processIds.Any(pid => pid == owned.ProcessId && StillRunning(owned));

    private bool StillRunning(ProcessIdentity owned) => owned.IsSameProcessAs(SafeIdentify(owned.ProcessId));

    private ProcessIdentity? SafeIdentify(int processId)
    {
        try
        {
            return _host.Identify(processId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't check process {ProcessId}.", processId);
            return null;
        }
    }

    private const string RemoteObsMessage = "Stream Studio is set to use OBS on another computer, so it can't open or show OBS here.";

    /// <summary>Why nothing here opens, shows, restarts or closes OBS: Stream Studio doesn't use it (finding its files still works, for importing).</summary>
    internal const string BuiltInEngineMessage = "Stream Studio is using its built-in video engine, so it leaves OBS alone. To use your own OBS instead, change Video engine in Settings.";

    private bool UsesBuiltInEngine => _settings.Current.UsesBuiltInEngine();

    private bool IsLocalObs() => IsLocalHost(_settings.Current.Obs.Host);

    // Completes the address the way the connection to OBS writes it; any port reads the same.
    private const int ProbePort = 4455;

    /// <summary>
    /// True for OBS on this PC: no host, exactly "localhost", or a loopback address (127.x.x.x, ::1). Anything else is
    /// another computer: a name that only starts like one ("127.example.com" can lead anywhere), and any text with more
    /// than a host in it, such as a user name ("127.0.0.1@example.com" connects to example.com). It's read as the
    /// connection to OBS reads it (<see cref="ObsWebSocketClient.ConnectAsync"/>), with a bare IPv6 address in brackets.
    /// </summary>
    internal static bool IsLocalHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        var text = host.Trim();
        var authority = text.Contains(':') && !text.StartsWith('[') && IPAddress.TryParse(text, out _) ? $"[{text}]" : text;
        if (!Uri.TryCreate($"ws://{authority}:{ProbePort}", UriKind.Absolute, out var uri)) return false;
        if (uri.UserInfo.Length > 0 || uri.Port != ProbePort || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0) return false;
        return uri.HostNameType switch
        {
            // The text itself: .NET also reads "loopback" as this PC, which Windows may not.
            UriHostNameType.Dns => string.Equals(text, "localhost", StringComparison.OrdinalIgnoreCase),
            UriHostNameType.IPv4 or UriHostNameType.IPv6 => IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address),
            _ => false,
        };
    }

    private void SetActivity(string? activity)
    {
        _activity = activity;
        bool changed;
        lock (_statusLock)
        {
            changed = _status.Activity != activity;
            _status = _status with { Activity = activity };
        }

        if (changed) RaiseStatusChanged();
    }

    private void RaiseStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "An OBS status listener failed.");
        }
    }
}
