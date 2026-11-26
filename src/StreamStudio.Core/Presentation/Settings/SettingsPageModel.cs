using System.Reflection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Reimport;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Presentation.Engine;
using StreamStudio.Core.Presentation.Logging;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Settings;

/// <summary>What the Settings page remembers between renders (the rest it reads live from the services).</summary>
public sealed record SettingsPageState(
    ToolInstallProgress? Progress,
    string? Message,
    string EncoderAuto,
    string? LanNameProblem,
    bool Switching,
    bool ObsOpen,
    ProblemsNote? Problems = null);

/// <summary>What happened after she pressed a button in the Problems and logs card, and whether it went wrong.</summary>
public sealed record ProblemsNote(string Text, bool IsProblem);

/// <summary>What the page does after she picks a video engine.</summary>
public enum EngineChoiceOutcome
{
    Nothing,
    SwitchedToOwnObs,
    SwitchedToBuiltIn,
    OpenEngineSetup,
}

/// <summary>
/// The Settings page's logic: the video engine card, streaming tools, streaming and app options, and the problem
/// reports. The page only draws it and handles files, confirmations and navigation. <see cref="Changed"/> can
/// arrive on any thread.
/// </summary>
public sealed class SettingsPageModel : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IStudioActivity _activity;
    private readonly ISecretStore _secrets;
    private readonly IStudioService _studio;
    private readonly IToolsManager _tools;
    private readonly IRelayEngine _relay;
    private readonly IObsController _obs;
    private readonly IEngineSupervisor _engine;
    private readonly IObsImport _import;
    private readonly ISceneImportBringOver _bringOver;
    private readonly IObsProcess _obsProcess;
    private readonly AppPaths _paths;
    private readonly IOverlayInfo _overlay;
    private readonly ILogHistory _logs;
    private readonly ICrashReportWriter _crashes;
    private readonly ISecretMasker _masker;
    private readonly ILogger<SettingsPageModel> _logger;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly IDisposable _obsWatch;
    private SettingsPageState _state;
    private bool _disposed;

    public SettingsPageModel(
        ISettingsService settings,
        IStudioActivity activity,
        ISecretStore secrets,
        IStudioService studio,
        IToolsManager tools,
        IRelayEngine relay,
        IObsController obs,
        IEngineSupervisor engine,
        IObsImport import,
        ISceneImportBringOver bringOver,
        IObsProcess obsProcess,
        AppPaths paths,
        IOverlayInfo overlay,
        ILogHistory logs,
        ICrashReportWriter crashes,
        ISecretMasker masker,
        ILogger<SettingsPageModel> logger,
        TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _settings = settings;
        _activity = activity;
        _secrets = secrets;
        _studio = studio;
        _tools = tools;
        _relay = relay;
        _obs = obs;
        _engine = engine;
        _import = import;
        _bringOver = bringOver;
        _obsProcess = obsProcess;
        _paths = paths;
        _overlay = overlay;
        _logs = logs;
        _crashes = crashes;
        _masker = masker;
        _logger = logger;
        _state = new SettingsPageState(null, null, SettingsPageWords.EncoderChecking, null, false, obsProcess.Status.IsRunning);

        settings.Changed += OnAnyChanged;
        tools.Changed += OnAnyChanged;
        relay.StatusChanged += OnAnyChanged;
        activity.Changed += OnAnyChanged;
        obs.StatusChanged += OnAnyChanged;
        engine.StatusChanged += OnAnyChanged;
        obsProcess.StatusChanged += OnObsProcessChanged;
        _obsWatch = obsProcess.Watch();
    }

    /// <summary>Raised when the page should draw again. Can arrive on any thread.</summary>
    public event EventHandler? Changed;

    public SettingsPageState State
    {
        get { lock (_gate) { return _state; } }
    }

    public AppSettings Current => _settings.Current;
    public string? LoadWarning => _settings.LoadWarning ?? _secrets.LoadWarning ?? _studio.LoadWarning;
    public bool BuiltIn => _settings.Current.UsesBuiltInEngine();
    public bool Live => _activity.Busy != StudioBusy.Nothing;
    public bool Recording => _activity.Busy == StudioBusy.Recording;
    public BuiltInEngineStatus EngineStatus => _engine.Status;
    public LanIngestStatus LanStatus => _relay.LanStatus;
    public bool HasStreamlabsCollections => _bringOver.ListStreamlabsCollections().Count > 0;
    public int? ProgressPercent => State.Progress?.Fraction is double fraction ? (int)Math.Round(fraction * 100) : null;
    public VideoEngineCardView Card => VideoEnginePresenter.Card(_settings.Current, _engine.Status, _obs.Status, _tools.Status, _import.LastReport is not null, Live, recording: Recording);
    public string ToolsSummary => VideoEnginePresenter.ToolsSummary(_tools.Status, BuiltIn);
    public int ReportCount => _crashes.List().Count;
    public string ReportsDirectory => _crashes.Directory;
    public string LogDirectory => _logs.LogDirectory;

    public string CloseWindowHint => _settings.Current.CloseWindow switch
    {
        CloseWindowAction.Quit => SettingsPageWords.CloseQuitHint,
        CloseWindowAction.Tray => SettingsPageWords.CloseTrayHint,
        _ => SettingsPageWords.CloseAskHint,
    };

    public string LanNameHint => !LanIngest.ObsIsOnAnotherPc(_settings.Current)
        ? SettingsPageWords.LanNameHintOtherPc
        : SettingsPageWords.LanNameHintSamePc;

    public void RetryEngine() => _engine.Retry();

    public Task StartAsync() => DetectAutoEncoderAsync();

    public async Task<EngineChoiceOutcome> ChooseEngineAsync(VideoEngineKind kind, Func<ConfirmView, Task<bool>> confirm)
    {
        if (State.Switching || Live || kind == (_settings.Current.VideoEngine ?? VideoEngineKind.OwnObs)) return EngineChoiceOutcome.Nothing;
        Update(s => s with { Switching = true });
        try
        {
            if (kind == VideoEngineKind.OwnObs)
            {
                if (!await confirm(VideoEnginePresenter.SwitchToOwnObs(Live, Recording)) || Live) return EngineChoiceOutcome.Nothing;
                _settings.Update(s => s.VideoEngine = VideoEngineKind.OwnObs, HistoryWords.SwitchedVideoEngine);
                return EngineChoiceOutcome.SwitchedToOwnObs;
            }

            // The first time, the setup page offers to copy her OBS scenes and downloads the engine.
            var hasScenes = System.IO.File.Exists(_paths.EngineScenesFile);
            if (!hasScenes || _tools.EngineRuntimeDirectory is null) return EngineChoiceOutcome.OpenEngineSetup;

            _settings.Update(s =>
            {
                s.VideoEngine = VideoEngineKind.BuiltIn;
                s.BuiltInEngine.SetupOfferDismissed = true;
            }, HistoryWords.SwitchedVideoEngine);
            return EngineChoiceOutcome.SwitchedToBuiltIn;
        }
        finally
        {
            Update(s => s with { Switching = false });
        }
    }

    public async Task RepairToolsAsync()
    {
        try
        {
            await _tools.InstallAsync(new InOrderProgress<ToolInstallProgress>(p => Update(s => s with { Progress = p })));
            Update(s => s with { Message = SettingsPageWords.ToolsReady });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Checking and repairing the streaming tools failed");
            Update(s => s with { Message = _masker.Mask(ex.Message) });
        }
        finally
        {
            Update(s => s with { Progress = null });
        }
    }

    public async Task ImportZipsAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths) await _tools.ImportZipAsync(path, new InOrderProgress<ToolInstallProgress>(p => Update(s => s with { Progress = p })));
        Update(s => s with { Progress = null, Message = paths.Count == 0 ? null : SettingsPageWords.ToolsImported });
    }

    public async Task UseFfmpegAsync(string? path)
    {
        var result = await _tools.SetCustomFfmpegAsync(path);
        var ok = path is null ? SettingsPageWords.UsingDownloadedFfmpeg : SettingsPageWords.UsingFfmpeg(result.Version);
        Update(s => s with { Message = result.Ok ? ok : string.Join(" ", result.Problems) });
    }

    public void SetBitrate(string? value) { if (int.TryParse(value, out var kbps)) _settings.Update(s => s.Relay.ObsVideoBitrateKbps = Math.Clamp(kbps, 500, 20000), HistoryWords.ChangedVideoQuality, "relay.bitrate"); }

    public void SetVerticalPreset(string? value) { if (Enum.TryParse<VerticalPreset>(value, out var preset)) _settings.Update(s => s.Relay.VerticalPreset = preset, HistoryWords.ChangedVerticalLook); }

    public void SetEncoder(string? value)
    {
        if (Enum.TryParse<EncoderPreference>(value, out var encoder)) _settings.Update(s => s.Relay.Encoder = encoder, HistoryWords.ChangedEncoder);
        _ = DetectAutoEncoderAsync();
    }

    public void SetTheme(string? value) { if (Enum.TryParse<ThemePreference>(value, out var theme)) _settings.Update(s => s.Theme = theme, HistoryWords.ChangedTheme); }

    public void SetCloseWindow(string? value) { if (Enum.TryParse<CloseWindowAction>(value, out var action)) _settings.Update(s => s.CloseWindow = action, HistoryWords.ChangedCloseBehaviour); }

    public void SetBool(Action<AppSettings> mutate) => _settings.Update(mutate, HistoryWords.ChangedSetting);

    public static bool ToBool(object? value) => value as bool? ?? string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);

    public void SetKeepDays(string? value)
    {
        if (int.TryParse(value, out var days) && ProblemReportSettings.KeepDaysChoices.Contains(days)) _settings.Update(s => s.Problems.KeepDays = days, HistoryWords.ChangedSetting);
    }

    public async Task SetPortAsync(string? value)
    {
        if (!int.TryParse(value, out var port)) return;
        _settings.Update(s => s.Relay.IngestPort = Math.Clamp(port, 1024, 65535), HistoryWords.ChangedPort, "relay.port");
        await RestartRelayIfSafeAsync(BuiltIn ? SettingsPageWords.PortSavedBuiltIn : SettingsPageWords.PortSavedOwnObs);
    }

    public async Task SetLanAsync(object? value)
    {
        Update(s => s with { LanNameProblem = null });
        _settings.Update(s => s.Relay.AllowLanIngest = ToBool(value), HistoryWords.ChangedOtherPc);
        await RestartRelayIfSafeAsync(_settings.Current.Relay.AllowLanIngest ? SettingsPageWords.LanAllowed : SettingsPageWords.LanOnlyThisPc);
    }

    /// <summary>Her other PC, as she typed it. The relay looks it up and lets it in by itself (no restart needed).</summary>
    public void SetLanPublisher(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !LanIngest.IsValidName(value))
        {
            Update(s => s with { LanNameProblem = SettingsPageWords.LanNameProblem });
            return;
        }

        Update(s => s with { LanNameProblem = null });
        _settings.Update(s => s.Relay.LanPublisherAddress = LanIngest.NormalizeName(value), HistoryWords.ChangedOtherPc, "relay.lan");
    }

    /// <summary>The text she copies to send with a question, with keys and her profile folder masked.</summary>
    public string BuildDiagnostics()
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        return DiagnosticsBuilder.Build(new DiagnosticsSnapshot(version, Environment.OSVersion.VersionString, _tools.Status, _relay.Status, _obs.Status, _overlay.ObsClientCount, _overlay.BrowserClientCount, _settings.Current, _logs.Recent(300)), _masker.Mask);
    }

    public void NoteDiagnosticsCopied() => Update(s => s with { Problems = new ProblemsNote(ProblemsWords.CopiedHelpInfo, false) });

    /// <summary>
    /// Saves a zip of the notes and logs where she picks. Not an undoable change, like Copy help info. A cancelled picker
    /// does nothing; a failure says so plainly and the button is offered again.
    /// </summary>
    public async Task SaveProblemReportAsync(Func<string, string, string, Task<string?>> pickSaveFile)
    {
        ArgumentNullException.ThrowIfNull(pickSaveFile);
        var now = _time.GetUtcNow();
        var path = await pickSaveFile(ProblemsWords.SaveReportTitle, ProblemsWords.ReportFilter, ProblemsWords.ReportFileName(now.ToLocalTime())).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var help = BuildDiagnostics();
            var days = _settings.Current.Problems.KeepDaysOrDefault;
            var logs = _paths.LogsDir;
            var mask = _masker.Mask;
            await Task.Run(() => ProblemReportBuilder.Write(logs, days, now, help, mask, path)).ConfigureAwait(false);
            Update(s => s with { Problems = new ProblemsNote(ProblemsWords.SavedReport, false) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning(ex, "The problem report couldn't be saved.");
            Update(s => s with { Problems = new ProblemsNote(ProblemsWords.ReportFailed, true) });
        }
    }

    public void DeleteReports() => Update(s => s with { Problems = new ProblemsNote(ProblemsWords.Deleted(_crashes.DeleteAll()), false) });

    public void RunSetupAgain() => _settings.Update(s => s.FirstRunCompleted = false);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _settings.Changed -= OnAnyChanged;
        _tools.Changed -= OnAnyChanged;
        _relay.StatusChanged -= OnAnyChanged;
        _activity.Changed -= OnAnyChanged;
        _obs.StatusChanged -= OnAnyChanged;
        _engine.StatusChanged -= OnAnyChanged;
        _obsProcess.StatusChanged -= OnObsProcessChanged;
        _obsWatch.Dispose();
    }

    private async Task RestartRelayIfSafeAsync(string savedMessage)
    {
        if (_relay.Status.Phase == RelayPhase.Live)
        {
            Update(s => s with { Message = SettingsPageWords.AppliesAfterStop(savedMessage) });
            return;
        }

        try
        {
            await _relay.StartAsync();
            Update(s => s with { Message = savedMessage });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Restarting the relay after a settings change failed");
            Update(s => s with { Message = _masker.Mask(ex.Message) });
        }
    }

    private async Task DetectAutoEncoderAsync()
    {
        try
        {
            var info = await _relay.DetectVerticalEncoderAsync();
            Update(s => s with { EncoderAuto = info.DisplayName });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not tell which encoder Auto would pick");
            Update(s => s with { EncoderAuto = SettingsPageWords.EncoderAutoLater });
        }
    }

    private void OnObsProcessChanged(object? sender, EventArgs e) => Update(s => s with { ObsOpen = _obsProcess.Status.IsRunning });

    private void OnAnyChanged(object? sender, EventArgs e) => Raise();

    private void Update(Func<SettingsPageState, SettingsPageState> change)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var next = change(_state);
            if (next == _state) return;
            _state = next;
        }

        Raise();
    }

    private void Raise()
    {
        if (!_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }
}
