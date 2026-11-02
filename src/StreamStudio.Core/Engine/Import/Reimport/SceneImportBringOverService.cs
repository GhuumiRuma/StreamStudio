using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine.Import.Streamlabs;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Engine.Import.Reimport;

internal sealed class SceneImportBringOverService : ISceneImportBringOver
{
    internal const string LedgerFileName = "import-ledger.json";
    internal const string LastUndoFileName = "import-last-undo.json";

    private static readonly JsonSerializerOptions Json = new()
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
    private readonly IStreamlabsScenes? _streamlabs;
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ObsImportOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SceneImportUndoState? _lastUndo;
    private bool _undoLoaded;

    public SceneImportBringOverService(
        ISettingsService settings,
        IToolsManager tools,
        IRelayEngine relay,
        IEngineSupervisor supervisor,
        IOverlayInfo overlay,
        IObsProcess? obsProcess,
        IStreamlabsScenes? streamlabs,
        AppPaths paths,
        TimeProvider time,
        ILogger<SceneImportBringOverService> logger,
        ObsImportOptions? options = null)
    {
        _settings = settings;
        _tools = tools;
        _relay = relay;
        _supervisor = supervisor;
        _overlay = overlay;
        _obsProcess = obsProcess;
        _streamlabs = streamlabs;
        _paths = paths;
        _time = time;
        _logger = logger;
        _options = options ?? new ObsImportOptions();
    }

    private string LedgerPath => Path.Combine(_paths.EngineDir, LedgerFileName);
    private string LastUndoPath => Path.Combine(_paths.EngineDir, LastUndoFileName);

    public SceneImportUndoState? LastUndo
    {
        get
        {
            if (!_undoLoaded)
            {
                _lastUndo = ReadJson<SceneImportUndoState>(LastUndoPath);
                _undoLoaded = true;
            }

            return _lastUndo;
        }
    }

    public Task<IReadOnlyList<SceneImportCollectionOption>> ListObsCollectionsAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<SceneImportCollectionOption>>(() =>
        {
            if (FindObsRoot() is not { } root)
            {
                return [];
            }

            return ObsImportLocator.ListCollections(root)
                .Select(c => new SceneImportCollectionOption(c.Path, c.Name, c.Modified, c.IsDefault, c.IsDefault ? "OBS opens this one" : null))
                .ToList();
        }, cancellationToken);

    public IReadOnlyList<SceneImportCollectionOption> ListStreamlabsCollections() =>
        _streamlabs?.ListCollections()
            .Select(c => new SceneImportCollectionOption(c.Id, c.Name, c.Modified, c.IsActive, c.Modified is null ? null : "Last changed " + c.Modified.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)))
            .ToList() ?? [];

    public async Task<SceneImportPlan> PreviewObsAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        var files = await Task.Run(() => ReadObs(collectionId), cancellationToken).ConfigureAwait(false);
        var plan = ObsImportMapper.Map(new ObsImportInput(
            files.Collection,
            files.CollectionName,
            files.BasicIni,
            files.StreamEncoder,
            _overlay.OverlayUrl,
            _settings.Current.Obs.OverlaySourceName is { Length: > 0 } overlayName ? overlayName : "Stream Studio Overlay",
            _options.PathExists));
        return Compare(new SceneImportOrigin(SceneImportOriginKind.Obs, files.CollectionPath, files.CollectionName), plan.Collection, plan.Notes);
    }

    public Task<SceneImportPlan> PreviewStreamlabsAsync(string collectionId, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var (canvasWidth, canvasHeight) = EngineSettingsFile.ReadCanvas(_paths.EngineSettingsFile);
            var converted = _streamlabs?.Convert(collectionId, canvasWidth, canvasHeight)
                ?? throw new ObsImportException("Stream Studio couldn't read that Streamlabs collection. Try again in a moment.");
            var mapped = ObsImportMapper.Map(new ObsImportInput(
                converted.ObsCollection,
                converted.CollectionName,
                null,
                null,
                _overlay.OverlayUrl,
                _settings.Current.Obs.OverlaySourceName is { Length: > 0 } overlayName ? overlayName : "Stream Studio Overlay",
                _options.PathExists));
            var notes = converted.Notes.Concat(mapped.Notes).ToList();
            if (converted.SourceCanvasWidth != canvasWidth || converted.SourceCanvasHeight != canvasHeight)
            {
                notes.Insert(0, new ObsImportNote(ObsImportNoteKind.Changed,
                    $"Your Streamlabs layouts were made for a {converted.SourceCanvasWidth}×{converted.SourceCanvasHeight} picture, so they're resized to fit Stream Studio's {canvasWidth}×{canvasHeight} picture."));
            }

            return Compare(new SceneImportOrigin(SceneImportOriginKind.Streamlabs, collectionId, converted.CollectionName), mapped.Collection, notes);
        }, cancellationToken);

    public async Task<SceneImportResult> ApplyAsync(SceneImportApplyRequest request, IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new ObsImportException("Stream Studio is already bringing changes over.");
        }

        try
        {
            await EnsureNotLiveAsync(cancellationToken).ConfigureAwait(false);
            await EnsureEngineInstalledAsync(progress, cancellationToken).ConfigureAwait(false);
            await EnsureNotLiveAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(new ObsImportProgress("Backing up your scenes…"));
            var now = _time.GetUtcNow();
            FileState scenesBefore;
            FileState ledgerBefore;
            BackupPaths backup;

            // The engine saves her scenes when it stops, so read them only once it's paused.
            await using (await _supervisor.PauseAsync("Bringing scene changes over…", cancellationToken).ConfigureAwait(false))
            {
                scenesBefore = FileState.Read(_paths.EngineScenesFile);
                ledgerBefore = FileState.Read(LedgerPath);
                var next = SceneImportComparer.ApplyChoices(ReadCurrentCollection(), request.Plan, request.Choices);
                var nextText = WebAddressSecrets.ProtectCollection((JsonObject)next.DeepClone()).ToJsonString(Json);
                progress?.Report(new ObsImportProgress("Saving the changes…"));
                try
                {
                    backup = KeepBackup(request.Plan.Origin, scenesBefore, ledgerBefore, now);
                    EngineSettingsFile.WriteAtomically(_paths.EngineScenesFile, nextText);
                    var ledger = LoadLedger();
                    ledger.Origins ??= new(StringComparer.Ordinal);
                    ledger.Origins[request.Plan.Origin.Key] = SceneImportComparer.BuildLedger(request.Plan.Origin, request.Plan.IncomingCollection, next);
                    SaveLedger(ledger);
                    SaveUndo(new SceneImportUndoState(request.Plan.Origin.DisplayName, backup.ScenesBackup, now));
                    PruneBackups();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    scenesBefore.Restore();
                    ledgerBefore.Restore();
                    _logger.LogWarning(ex, "Couldn't write brought-over scenes.");
                    throw new ObsImportException("Stream Studio couldn't save the changes, so nothing was changed. Check there's free disk space and try again.", ex);
                }
            }

            if (_options.StartEngineAfterBringOver)
            {
                progress?.Report(new ObsImportProgress("Restarting the video engine…"));
                try
                {
                    await StartAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await RollBackAsync(scenesBefore, ledgerBefore).ConfigureAwait(false);
                    throw;
                }
            }

            var applied = request.Plan.Changes.Count(c => SceneImportComparer.ChoiceFor(c, request.Choices) != SceneImportChoiceKind.KeepMine);
            var notes = request.Plan.Notes.Select(n => n.Text).Distinct(StringComparer.Ordinal).ToList();
            return new SceneImportResult("Changes brought over", applied == 1 ? "1 change was brought into Stream Studio." : applied + " changes were brought into Stream Studio.", applied, backup.ScenesBackup, notes, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SceneImportResult> UndoLastAsync(IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var undo = LastUndo ?? throw new ObsImportException("There isn't a recent bring-over to undo.");
        await EnsureNotLiveAsync(cancellationToken).ConfigureAwait(false);
        var scenesBackup = undo.BackupPath;
        var ledgerBackup = scenesBackup + ".ledger";
        if (!File.Exists(scenesBackup))
        {
            throw new ObsImportException("Stream Studio couldn't find the backup to undo that change.");
        }

        progress?.Report(new ObsImportProgress("Putting your scenes back…"));
        var scenesBefore = FileState.Read(_paths.EngineScenesFile);
        var ledgerBefore = FileState.Read(LedgerPath);
        await using (await _supervisor.PauseAsync("Undoing brought-over scene changes…", cancellationToken).ConfigureAwait(false))
        {
            try
            {
                EngineSettingsFile.WriteAtomically(_paths.EngineScenesFile, File.ReadAllText(scenesBackup));
                if (File.Exists(ledgerBackup))
                {
                    EngineSettingsFile.WriteAtomically(LedgerPath, File.ReadAllText(ledgerBackup));
                }
                else if (File.Exists(LedgerPath))
                {
                    File.Delete(LedgerPath);
                }

                ClearUndo();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                scenesBefore.Restore();
                ledgerBefore.Restore();
                throw new ObsImportException("Stream Studio couldn't undo that change. Your scenes were left as they were.", ex);
            }
        }

        if (!_options.StartEngineAfterBringOver)
        {
            return new SceneImportResult("Undo complete", "Stream Studio put your scenes back to before the last bring-over.", 0, scenesBackup, [], false);
        }

        try
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await RollBackAsync(scenesBefore, ledgerBefore).ConfigureAwait(false);
            throw;
        }

        return new SceneImportResult("Undo complete", "Stream Studio put your scenes back to before the last bring-over.", 0, scenesBackup, [], false);
    }

    private SceneImportPlan Compare(SceneImportOrigin origin, JsonObject incoming, IReadOnlyList<ObsImportNote> notes)
    {
        var ledger = LoadLedger();

        // Copied from OBS before Stream Studio kept track (0.3), so a scene missing in OBS may be one she removed there.
        var legacy = origin.Kind == SceneImportOriginKind.Obs
            && _settings.Current.BuiltInEngine.ImportedFromObsAt is not null
            && !(ledger.Origins?.Keys.Any(k => k.StartsWith(SceneImportOriginKind.Obs + ":", StringComparison.Ordinal)) ?? false);
        return SceneImportComparer.Compare(new SceneImportCompareInput(origin, ReadCurrentCollection(), incoming, ledger, _time.GetUtcNow(), legacy), notes);
    }

    private string? FindObsRoot() => ObsImportLocator.FindConfigRoot(_obsProcess, _options.Environment, _options.AppDataFolder);

    private ObsImportFiles ReadObs(string collectionId)
    {
        var root = FindObsRoot() ?? throw new ObsImportException("Stream Studio couldn't find OBS's settings on this PC.");
        return ObsImportLocator.Read(root, collectionId) ?? throw new ObsImportException("Stream Studio couldn't read that OBS collection. Try again in a moment.");
    }

    private JsonObject ReadCurrentCollection()
    {
        try
        {
            if (!File.Exists(_paths.EngineScenesFile))
            {
                return new JsonObject { ["name"] = "Stream Studio", ["sources"] = new JsonArray() };
            }

            using var stream = new FileStream(_paths.EngineScenesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return WebAddressSecrets.RevealCollection(JsonNode.Parse(stream)?.AsObject() ?? new JsonObject { ["sources"] = new JsonArray() });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Couldn't read the current engine scenes for bring-over.");
            return new JsonObject { ["name"] = "Stream Studio", ["sources"] = new JsonArray() };
        }
    }

    private async Task EnsureNotLiveAsync(CancellationToken cancellationToken)
    {
        if (_relay.Status.Phase == RelayPhase.Live || await EngineStreamingAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new ObsImportException("You're live right now. Stop streaming first, then bring changes over.");
        }
    }

    private async Task<bool> EngineStreamingAsync(CancellationToken cancellationToken)
    {
        if (_supervisor.Current is not { IsOpen: true } current) return false;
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
        if (_tools.EngineRuntimeDirectory is not null) return;
        progress?.Report(new ObsImportProgress("Downloading the video engine…", 0));
        var download = progress is null ? null : new InlineProgress<ToolInstallProgress>(p => progress.Report(new ObsImportProgress(p.Stage, p.Fraction)));
        await _tools.InstallEngineAsync(download, cancellationToken).ConfigureAwait(false);
        if (_tools.EngineRuntimeDirectory is null)
        {
            throw new ObsImportException(_tools.Status.EngineError ?? "The video engine couldn't be downloaded. Check your internet connection and try again.");
        }
    }

    private async Task StartAsync(CancellationToken cancellationToken)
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
            throw new ObsImportException($"The video engine couldn't start, so Stream Studio put everything back the way it was. {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ObsImportException("The video engine took too long to start, so Stream Studio put everything back the way it was. Try again.", ex);
        }

        if (connection.Info.CreatedDefaultCollection || connection.Info.RestoredFromBackup is not null)
        {
            throw new ObsImportException("The video engine couldn't open those scenes, so Stream Studio put everything back the way it was.");
        }
    }

    private async Task RollBackAsync(FileState scenes, FileState ledger)
    {
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using (await _supervisor.PauseAsync("Putting your scenes back…", wait.Token).ConfigureAwait(false))
            {
                scenes.Restore();
                ledger.Restore();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't fully undo bringing scene changes over.");
        }
    }

    private BackupPaths KeepBackup(SceneImportOrigin origin, FileState scenes, FileState ledger, DateTimeOffset now)
    {
        var stamp = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var prefix = origin.Kind == SceneImportOriginKind.Obs ? "before-obs-changes" : "before-streamlabs";
        var scenesPath = Path.Combine(_paths.EngineBackupsDir, $"{prefix}-{stamp}.json");
        EngineSettingsFile.WriteAtomically(scenesPath, scenes.Text ?? "{\"name\":\"Stream Studio\",\"sources\":[]}");
        if (ledger.Text is not null)
        {
            EngineSettingsFile.WriteAtomically(scenesPath + ".ledger", ledger.Text);
        }
        else if (File.Exists(scenesPath + ".ledger"))
        {
            File.Delete(scenesPath + ".ledger");
        }

        return new BackupPaths(scenesPath);
    }

    private void PruneBackups()
    {
        if (!Directory.Exists(_paths.EngineBackupsDir)) return;

        // Only bring-over backups. The backup from the first copy (before-import-*) is never pruned.
        foreach (var backup in Directory.EnumerateFiles(_paths.EngineBackupsDir, "before-obs-changes-*.json")
                     .Concat(Directory.EnumerateFiles(_paths.EngineBackupsDir, "before-streamlabs-*.json"))
                     .OrderByDescending(File.GetCreationTimeUtc)
                     .Skip(10))
        {
            TryDelete(backup);
            TryDelete(backup + ".ledger");
        }
    }

    private ImportLedger LoadLedger() => ReadJson<ImportLedger>(LedgerPath) ?? new ImportLedger();

    private void SaveLedger(ImportLedger ledger) => EngineSettingsFile.WriteAtomically(LedgerPath, JsonSerializer.Serialize(ledger, Json));

    private void SaveUndo(SceneImportUndoState state)
    {
        _lastUndo = state;
        _undoLoaded = true;
        EngineSettingsFile.WriteAtomically(LastUndoPath, JsonSerializer.Serialize(state, Json));
    }

    private void ClearUndo()
    {
        _lastUndo = null;
        _undoLoaded = true;
        if (File.Exists(LastUndoPath)) File.Delete(LastUndoPath);
    }

    private static T? ReadJson<T>(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return default;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record BackupPaths(string ScenesBackup);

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

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
