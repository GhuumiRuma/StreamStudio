using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StreamStudio.Core.Engine.Import.Reimport;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.Secrets;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine.Import;

internal sealed record ObsImportOptions
{
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    public string AppDataFolder { get; init; } = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);

    /// <summary>How long the engine may take to start with the copied scenes (browser sources can be slow).</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(90);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Whether a file or folder a source shows is on this PC.</summary>
    public Func<string, bool> PathExists { get; init; } = static path => File.Exists(path) || Directory.Exists(path);

    /// <summary>Tests can leave the engine stopped after a bring-over that includes fake device sources.</summary>
    internal bool StartEngineAfterBringOver { get; init; } = true;
}

/// <summary>
/// Copies her OBS scenes into the built-in engine: reads them (read-only), maps them, downloads the engine if
/// needed, writes them while the engine is stopped, switches to the built-in engine and starts it. If the engine
/// can't open them, everything is put back the way it was.
/// </summary>
internal sealed class ObsImportService : IObsImport
{
    internal const string ReportFileName = "import-report.json";

    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ISettingsService _settings;
    private readonly IToolsManager _tools;
    private readonly IRelayEngine _relay;
    private readonly IEngineSupervisor _supervisor;
    private readonly IOverlayInfo _overlay;
    private readonly IObsProcess? _obsProcess;
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ObsImportOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _reportLock = new();
    private ObsImportReport? _lastReport;
    private bool _reportLoaded;

    public ObsImportService(
        ISettingsService settings,
        IToolsManager tools,
        IRelayEngine relay,
        IEngineSupervisor supervisor,
        IOverlayInfo overlay,
        IObsProcess? obsProcess,
        AppPaths paths,
        TimeProvider time,
        ILogger<ObsImportService> logger,
        ObsImportOptions? options = null)
    {
        _settings = settings;
        _tools = tools;
        _relay = relay;
        _supervisor = supervisor;
        _overlay = overlay;
        _obsProcess = obsProcess;
        _paths = paths;
        _time = time;
        _logger = logger;
        _options = options ?? new ObsImportOptions();
    }

    private string ReportPath => Path.Combine(_paths.EngineDir, ReportFileName);

    public ObsImportReport? LastReport
    {
        get
        {
            lock (_reportLock)
            {
                if (!_reportLoaded)
                {
                    _lastReport = LoadReport();
                    _reportLoaded = true;
                }

                return _lastReport;
            }
        }
    }

    public Task<ObsImportAvailability> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            try
            {
                var files = Find();
                var (scenes, sources) = ObsImportMapper.Count(files.Collection);
                return new ObsImportAvailability(true, files.CollectionName, scenes, sources, null);
            }
            catch (ObsImportException ex)
            {
                return ObsImportAvailability.NotFound(ex.Message);
            }
        }, cancellationToken);

    public async Task<ObsImportReport> ImportAsync(IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new ObsImportException("Stream Studio is already copying your scenes.");
        }

        try
        {
            return await ImportCoreAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ObsImportReport> ImportCoreAsync(IProgress<ObsImportProgress>? progress, CancellationToken cancellationToken)
    {
        await EnsureNotLiveAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(new ObsImportProgress("Reading your OBS scenes…"));
        var files = await Task.Run(Find, cancellationToken).ConfigureAwait(false);
        var plan = ObsImportMapper.Map(new ObsImportInput(
            files.Collection,
            files.CollectionName,
            files.BasicIni,
            files.StreamEncoder,
            _overlay.OverlayUrl,
            _settings.Current.Obs.OverlaySourceName is { Length: > 0 } overlayName ? overlayName : "Stream Studio Overlay",
            _options.PathExists));

        await EnsureEngineInstalledAsync(progress, cancellationToken).ConfigureAwait(false);
        await EnsureNotLiveAsync(cancellationToken).ConfigureAwait(false);

        progress?.Report(new ObsImportProgress("Copying your scenes…"));
        var before = SettingsBefore.From(_settings.Current);
        FileState scenesBefore;
        FileState engineSettingsBefore;
        string? backup;
        var now = _time.GetUtcNow();
        await using (await _supervisor.PauseAsync("Copying your scenes from OBS…", cancellationToken).ConfigureAwait(false))
        {
            try
            {
                scenesBefore = FileState.Read(_paths.EngineScenesFile);
                engineSettingsBefore = FileState.Read(_paths.EngineSettingsFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Couldn't read the built-in engine's files before copying the OBS scenes.");
                throw new ObsImportException("Stream Studio couldn't get its scenes folder ready. Restart Stream Studio and try again.", ex);
            }

            try
            {
                backup = KeepBackup(scenesBefore, now);
                EngineSettingsFile.WriteAtomically(_paths.EngineScenesFile, WebAddressSecrets.ProtectCollection((JsonObject)plan.Collection.DeepClone()).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                EngineSettingsFile.WriteAtomically(_paths.EngineSettingsFile, EngineSettingsFile.Merge(engineSettingsBefore.Text, plan.Video, plan.Quality));
                SaveImportLedger(files, plan.Collection);
                _settings.Update(s =>
                {
                    s.VideoEngine = VideoEngineKind.BuiltIn;
                    s.BuiltInEngine.ImportedFromObsAt = now;
                    s.BuiltInEngine.SetupOfferDismissed = true;
                    if (plan.Quality is { } quality)
                    {
                        s.Relay.ObsVideoBitrateKbps = quality.VideoBitrateKbps;
                        s.Relay.ObsAudioBitrateKbps = quality.AudioBitrateKbps;
                    }
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Couldn't write the copied OBS scenes.");
                TryRestore(scenesBefore, engineSettingsBefore, before);
                throw new ObsImportException("Stream Studio couldn't save the copied scenes, so nothing was changed. Check there's free disk space and try again.", ex);
            }
        }

        progress?.Report(new ObsImportProgress("Starting the video engine with your scenes…"));
        EngineConnection connection;
        try
        {
            connection = await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsImportException or OperationCanceledException)
        {
            await RollBackAsync(scenesBefore, engineSettingsBefore, before).ConfigureAwait(false);
            throw;
        }

        progress?.Report(new ObsImportProgress("Checking your cameras and microphones…"));
        // Her scenes are in and the engine runs them, so the import has happened: finish the report even if the
        // screen was closed meanwhile (each check is bounded by the request timeout).
        var notes = plan.Notes.ToList();
        notes.AddRange(UnsupportedNotes(connection.Info.Unsupported));
        notes.AddRange(await DeviceNotesAsync(connection, plan.Devices, CancellationToken.None).ConfigureAwait(false));
        notes.AddRange(connection.Info.Notices.Select(n => new ObsImportNote(ObsImportNoteKind.Changed, n)));
        var report = new ObsImportReport(
            plan.CollectionName,
            plan.Scenes,
            plan.Sources,
            Describe(plan.Video, plan.Quality),
            notes.DistinctBy(n => n.Text).ToList(),
            now,
            backup);
        SaveReport(report);
        _logger.LogInformation(
            "Copied {Scenes} scenes and {Sources} sources from OBS into the built-in engine ({Notes} things to mention).",
            report.Scenes, report.Sources, report.Notes.Count);
        return report;
    }

    // --- Steps -------------------------------------------------------------------------------------------------

    private ObsImportFiles Find()
    {
        var root = ObsImportLocator.FindConfigRoot(_obsProcess, _options.Environment, _options.AppDataFolder)
            ?? throw new ObsImportException("Stream Studio couldn't find OBS's settings on this PC.");
        ObsImportFiles? files;
        try
        {
            files = ObsImportLocator.Read(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't read OBS's scene collection.");
            throw new ObsImportException("Stream Studio couldn't read OBS's scenes. Try again in a moment.", ex);
        }

        return files ?? throw new ObsImportException("OBS on this PC doesn't have any scenes to copy.");
    }

    private async Task EnsureNotLiveAsync(CancellationToken cancellationToken)
    {
        if (_relay.Status.Phase == RelayPhase.Live || await EngineStreamingAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new ObsImportException("You're live right now. Stop streaming first, then copy your scenes from OBS.");
        }
    }

    private async Task<bool> EngineStreamingAsync(CancellationToken cancellationToken)
    {
        if (_supervisor.Current is not { IsOpen: true } current)
        {
            return false;
        }

        try
        {
            var status = await current.Channel.RequestAsync("GetStreamStatus", null, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
            return status.ValueKind == JsonValueKind.Object && status.TryGetProperty("outputActive", out var active) && active.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is EngineRequestException or EngineDisconnectedException or TimeoutException)
        {
            return false;
        }
    }

    private async Task EnsureEngineInstalledAsync(IProgress<ObsImportProgress>? progress, CancellationToken cancellationToken)
    {
        if (_tools.EngineRuntimeDirectory is not null)
        {
            return;
        }

        progress?.Report(new ObsImportProgress("Downloading the video engine…", 0));
        var download = progress is null ? null : new InlineProgress<ToolInstallProgress>(p => progress.Report(new ObsImportProgress(p.Stage, p.Fraction)));
        await _tools.InstallEngineAsync(download, cancellationToken).ConfigureAwait(false);
        if (_tools.EngineRuntimeDirectory is null)
        {
            throw new ObsImportException(_tools.Status.EngineError ?? "The video engine couldn't be downloaded. Check your internet connection and try again.");
        }
    }

    /// <summary>Keeps a copy of the engine's scenes from before the import, next to its rolling backups.</summary>
    private string? KeepBackup(FileState scenes, DateTimeOffset now)
    {
        if (scenes.Text is null)
        {
            return null;
        }

        var stamp = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(_paths.EngineBackupsDir, $"before-import-{stamp}.json");
        EngineSettingsFile.WriteAtomically(path, scenes.Text);
        return path;
    }

    private async Task<EngineConnection> StartAsync(CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(_options.StartTimeout);
        EngineConnection connection;
        try
        {
            connection = await _supervisor.GetConnectionAsync(wait.Token).ConfigureAwait(false);
        }
        catch (EngineUnavailableException ex)
        {
            _logger.LogWarning("The built-in engine didn't start with the copied OBS scenes: {Reason}", ex.Message);
            throw new ObsImportException($"The video engine couldn't start, so Stream Studio put everything back the way it was. {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("The built-in engine didn't start in time with the copied OBS scenes.");
            throw new ObsImportException("The video engine took too long to start, so Stream Studio put everything back the way it was. Try again.", ex);
        }

        if (connection.Info.CreatedDefaultCollection || connection.Info.RestoredFromBackup is not null)
        {
            _logger.LogWarning("The built-in engine couldn't open the copied OBS scenes.");
            throw new ObsImportException("The video engine couldn't open your OBS scenes, so Stream Studio put everything back the way it was.");
        }

        return connection;
    }

    /// <summary>Puts the engine's files and the settings back (the engine stopped while the files change).</summary>
    private async Task RollBackAsync(FileState scenes, FileState engineSettings, SettingsBefore before)
    {
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using (await _supervisor.PauseAsync("Putting your scenes back…", wait.Token).ConfigureAwait(false))
            {
                Restore(scenes, engineSettings, before);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't fully undo copying the OBS scenes.");
            _settings.Update(before.Apply);
        }
    }

    private void Restore(FileState scenes, FileState engineSettings, SettingsBefore before)
    {
        _settings.Update(before.Apply);
        scenes.Restore();
        engineSettings.Restore();
    }

    private void TryRestore(FileState scenes, FileState engineSettings, SettingsBefore before)
    {
        try
        {
            Restore(scenes, engineSettings, before);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't fully undo copying the OBS scenes.");
        }
    }

    // --- Notes after the engine started --------------------------------------------------------------------------

    internal static IEnumerable<ObsImportNote> UnsupportedNotes(IReadOnlyList<EngineUnsupportedItem> items)
    {
        foreach (var item in items)
        {
            var plugin = FriendlyKind(item.Kind);
            yield return item.Filter is { } filter
                ? new ObsImportNote(ObsImportNoteKind.NotImported, $"The “{filter}” filter on “{item.Source}” needs {plugin}, which Stream Studio doesn't include, so it's skipped.")
                : new ObsImportNote(ObsImportNoteKind.NotImported, $"“{item.Source}” needs {plugin}, which Stream Studio doesn't include, so it stays blank.");
        }
    }

    /// <summary>The plugin a source or filter kind comes from, in her words.</summary>
    internal static string FriendlyKind(string kind)
    {
        var id = kind.ToLowerInvariant();
        return id switch
        {
            _ when id.StartsWith("vlc_source", StringComparison.Ordinal) => "the VLC plugin",
            _ when id.StartsWith("ndi", StringComparison.Ordinal) => "the NDI plugin",
            _ when id.StartsWith("spectralizer", StringComparison.Ordinal) => "the Spectralizer plugin",
            _ when id.StartsWith("waveform", StringComparison.Ordinal) => "the Waveform plugin",
            _ when id.StartsWith("streamfx", StringComparison.Ordinal) || id.StartsWith("obs-stream-effects", StringComparison.Ordinal) => "the StreamFX plugin",
            _ when id.StartsWith("move_", StringComparison.Ordinal) => "the Move plugin",
            _ when id.Contains("shader", StringComparison.Ordinal) => "the Shaderfilter plugin",
            _ when id.StartsWith("vst_filter", StringComparison.Ordinal) => "a VST plugin",
            _ when id.StartsWith("decklink", StringComparison.Ordinal) => "a Blackmagic DeckLink card",
            _ when id.StartsWith("aja", StringComparison.Ordinal) => "an AJA card",
            _ when id.StartsWith("game_capture", StringComparison.Ordinal) => "OBS's game capture",
            _ => $"the “{kind}” plugin",
        };
    }

    /// <summary>Notes the cameras, microphones and speakers the copied scenes use that aren't plugged in.</summary>
    private async Task<IReadOnlyList<ObsImportNote>> DeviceNotesAsync(EngineConnection connection, IReadOnlyList<ObsImportDevice> devices, CancellationToken cancellationToken)
    {
        var notes = new List<ObsImportNote>();
        foreach (var group in devices.GroupBy(d => d.Kind))
        {
            var kind = group.Key switch
            {
                ObsImportDeviceKind.Camera => EngineProtocol.DeviceKinds.Camera,
                ObsImportDeviceKind.Microphone => EngineProtocol.DeviceKinds.Microphone,
                _ => EngineProtocol.DeviceKinds.Speakers,
            };

            HashSet<string> present;
            try
            {
                var list = await connection.Channel.RequestAsync(EngineProtocol.GetDevices, new JsonObject { ["kind"] = kind }, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
                present = DeviceIds(list);
            }
            catch (Exception ex) when (ex is EngineRequestException or EngineDisconnectedException or TimeoutException)
            {
                _logger.LogWarning("Couldn't list the {Kind} devices to check the copied scenes: {Reason}", kind, ex.Message);
                continue;
            }

            foreach (var device in group.Where(d => !present.Contains(d.DeviceId)).DistinctBy(d => d.Source))
            {
                notes.Add(new ObsImportNote(ObsImportNoteKind.Action, device.Kind switch
                {
                    ObsImportDeviceKind.Camera => $"Camera not found: pick your camera for “{device.Source}” in Studio.",
                    ObsImportDeviceKind.Microphone => $"Microphone not found: pick your microphone for “{device.Source}” in the mixer.",
                    _ => $"Speakers not found: pick the speakers for “{device.Source}” in the mixer.",
                }));
            }
        }

        return notes;
    }

    private static HashSet<string> DeviceIds(JsonElement list)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (list.ValueKind == JsonValueKind.Object && list.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array)
        {
            foreach (var device in devices.EnumerateArray())
            {
                if (device.ValueKind == JsonValueKind.Object && device.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } value)
                {
                    ids.Add(value);
                }
            }
        }

        return ids;
    }

    internal static string? Describe(ObsImportVideo? video, ObsImportQuality? quality)
    {
        var parts = new List<string>();
        if (video is not null)
        {
            var fps = (double)video.FpsNumerator / video.FpsDenominator;
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{video.OutputWidth}×{video.OutputHeight} at {fps:0.##} fps"));
        }

        if (quality is not null)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{quality.VideoBitrateKbps} kbps"));
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    // --- The saved report --------------------------------------------------------------------------------------

    private void SaveReport(ObsImportReport report)
    {
        lock (_reportLock)
        {
            _lastReport = report;
            _reportLoaded = true;
        }

        try
        {
            EngineSettingsFile.WriteAtomically(ReportPath, JsonSerializer.Serialize(report, ReportJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't save the OBS import report.");
        }
    }

    private ObsImportReport? LoadReport()
    {
        try
        {
            return File.Exists(ReportPath) ? JsonSerializer.Deserialize<ObsImportReport>(File.ReadAllText(ReportPath), ReportJson) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Couldn't read the OBS import report.");
            return null;
        }
    }

    private void SaveImportLedger(ObsImportFiles files, JsonObject saved)
    {
        try
        {
            var path = Path.Combine(_paths.EngineDir, SceneImportBringOverService.LedgerFileName);
            var ledger = File.Exists(path) ? JsonSerializer.Deserialize<ImportLedger>(File.ReadAllText(path), ReportJson) ?? new ImportLedger() : new ImportLedger();
            var origin = new SceneImportOrigin(SceneImportOriginKind.Obs, files.CollectionPath, files.CollectionName);
            ledger.Origins[origin.Key] = SceneImportComparer.BuildLedger(origin, saved, saved);
            EngineSettingsFile.WriteAtomically(path, JsonSerializer.Serialize(ledger, ReportJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Couldn't save the OBS import ledger.");
        }
    }

    // --- Undo --------------------------------------------------------------------------------------------------

    /// <summary>A file's text before the import (null when it didn't exist), to put it back.</summary>
    private sealed record FileState(string Path, string? Text)
    {
        public static FileState Read(string path) => new(path, File.Exists(path) ? File.ReadAllText(path) : null);

        public void Restore()
        {
            if (Text is not null)
            {
                EngineSettingsFile.WriteAtomically(Path, Text);
            }
            else if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }

    /// <summary>The settings the import changes, to put them back.</summary>
    private sealed record SettingsBefore(VideoEngineKind? Engine, DateTimeOffset? ImportedAt, bool OfferDismissed, int VideoKbps, int AudioKbps)
    {
        public static SettingsBefore From(AppSettings settings) => new(
            settings.VideoEngine,
            settings.BuiltInEngine.ImportedFromObsAt,
            settings.BuiltInEngine.SetupOfferDismissed,
            settings.Relay.ObsVideoBitrateKbps,
            settings.Relay.ObsAudioBitrateKbps);

        public void Apply(AppSettings settings)
        {
            settings.VideoEngine = Engine;
            settings.BuiltInEngine.ImportedFromObsAt = ImportedAt;
            settings.BuiltInEngine.SetupOfferDismissed = OfferDismissed;
            settings.Relay.ObsVideoBitrateKbps = VideoKbps;
            settings.Relay.ObsAudioBitrateKbps = AudioKbps;
        }
    }

    /// <summary>Reports on the caller's thread (no synchronisation context needed).</summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
