using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs.Requests;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Keeps an up-to-date picture of OBS's scenes and sources, and makes changes to them. Structural changes (from
/// Stream Studio or from OBS itself) trigger one debounced batch refresh; frequent changes (scene switches,
/// show/hide, lock, moves) are patched straight from OBS's events, so nothing is polled.
/// </summary>
internal sealed partial class ObsStudioService : IObsStudio, IDisposable
{
    internal static TimeSpan RefreshDebounce { get; set; } = TimeSpan.FromMilliseconds(150);
    internal static TimeSpan CameraRecheckDelay { get; set; } = TimeSpan.FromSeconds(1.5);
    private const string CameraStartProblem = "A camera couldn't be turned off. Turn it off on the Studio page before you go live.";

    private readonly IObsConnection _obs;
    private readonly ISettingsService _settings;
    private readonly IOverlayInfo _overlay;
    private readonly ILogger<ObsStudioService> _logger;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _cameraStartGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<string> _checkedCameras = new(StringComparer.Ordinal);
    private readonly HashSet<string> _camerasBeingChecked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _camerasChangedWhileChecking = new(StringComparer.Ordinal);

    // The wizard's hidden helper sources (see ObsStudioState.Drafts). Kept across reconnects, since they're still in OBS,
    // but not across a scene collection switch: a source with the same name over there isn't the helper.
    private readonly HashSet<string> _drafts = new(StringComparer.Ordinal);

    // Changes OBS announced (or confirmed, see Confirm) while a refresh was reading. A refresh can read a scene switch's
    // "before" and finish after the switch was announced, so these are applied again on top of what it read. Kept only
    // while a refresh that started before them is still reading.
    private readonly List<(long Seq, Func<ObsStudioState, ObsStudioState> Change)> _announced = [];
    private readonly List<long> _refreshesReading = [];
    private long _announcedSeq;
    private long _refreshTicket;
    private long _appliedRefreshTicket;
    private ObsStudioState _state;
    private bool _refreshQueued;
    private bool _refreshRunning;
    private bool _collectionChanging;
    private int _generation;
    private long _camerasOffGeneration = -1;

    private long _sessionStamp;

    /// <summary>Changes when the engine connects, disconnects or another scene collection is loaded: what undo entries refer to is gone.</summary>
    public long SessionGeneration => Interlocked.Read(ref _sessionStamp);
    private IReadOnlyCollection<string>? _inputKinds;
    private bool _disposed;

    public ObsStudioService(IObsConnection obs, ISettingsService settings, IOverlayInfo overlay, ILogger<ObsStudioService> logger)
    {
        _obs = obs;
        _settings = settings;
        _overlay = overlay;
        _logger = logger;
        _state = ObsStudioState.Disconnected(OverlayName);
        _obs.Connected += OnConnected;
        _obs.Disconnected += OnDisconnected;
        _obs.EventReceived += OnObsEvent;
        if (_obs.IsConnected) OnConnected(this, EventArgs.Empty);
    }

    public ObsStudioState State { get { lock (_gate) return _state; } }

    public event EventHandler? StateChanged;

    private string OverlayName => _settings.Current.Obs.OverlaySourceName;

    public void SelectScene(string? sceneName) =>
        Update(s => sceneName is null || s.FindScene(sceneName) is null
            ? s with { SelectedScene = null, FollowProgram = true }
            : s with { SelectedScene = sceneName, FollowProgram = false });

    /// <summary>
    /// Listens for moves while the picture is being arranged. Moves made in OBS before that weren't announced, so
    /// positions are read fresh too: otherwise the handles would sit in the old spot and a drag would make it jump.
    /// </summary>
    public IDisposable WatchTransforms()
    {
        var lease = _obs.LeaseEvents(ObsEventSubscriptions.SceneItemTransformChanged);
        if (_obs.IsConnected) ScheduleRefresh();
        return lease;
    }

    public async Task<IReadOnlyCollection<string>> GetInputKindsAsync(CancellationToken cancellationToken = default)
    {
        var cached = Volatile.Read(ref _inputKinds);
        if (cached is not null) return cached;
        var generation = Volatile.Read(ref _generation);
        var response = await _obs.SendAsync(new GetInputKindList(false), cancellationToken).ConfigureAwait(false);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        if (response.TryGetProperty("inputKinds", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var kind in list.EnumerateArray()) if (kind.GetString() is { Length: > 0 } k) kinds.Add(k);
        }

        lock (_gate) { if (generation == _generation) _inputKinds = kinds; }
        return kinds;
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default) => RefreshCoreAsync(cancellationToken);

    /// <summary>
    /// Reads OBS again before a change returns, so a scene that was just made can be picked straight away
    /// (<see cref="SelectScene"/> ignores scenes it doesn't know yet).
    /// </summary>
    private Task RefreshAfterChangeAsync(CancellationToken cancellationToken) => RefreshCoreAsync(cancellationToken);

    /// <summary>
    /// Like <see cref="RefreshAfterChangeAsync"/> for a change that already worked: the picture is current when it returns,
    /// but a refresh that fails or is cancelled never makes the finished change look failed (a normal refresh follows).
    /// </summary>
    private async Task CatchUpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't read OBS again right after a change.");
            ScheduleRefresh();
        }
    }

    private void OnConnected(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _sessionStamp);
        lock (_gate)
        {
            _generation++;
            _inputKinds = null;
            _checkedCameras.Clear();
            _camerasChangedWhileChecking.Clear();
            _collectionChanging = false;
        }

        Update(s => s with { Connected = true, Loading = true, Error = null, Capabilities = _obs.Capabilities, OverlaySourceName = OverlayName });
        ScheduleRefresh();
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _sessionStamp);
        lock (_gate)
        {
            _generation++;
            _inputKinds = null;
            _checkedCameras.Clear();
            _camerasChangedWhileChecking.Clear();
        }

        Update(s => ObsStudioState.Disconnected(OverlayName) with { SelectedScene = s.SelectedScene, FollowProgram = s.FollowProgram });
    }

    private void OnObsEvent(object? sender, ObsEvent e)
    {
        try
        {
            HandleEvent(e);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't apply the OBS event {EventType}.", e.EventType);
        }
    }

    private void HandleEvent(ObsEvent e)
    {
        var data = e.EventData;
        switch (e.EventType)
        {
            case "CurrentProgramSceneChanged":
                var program = JsonRead.Text(data, "sceneName");
                Announce(s => s with { ProgramScene = program });
                break;
            case "CurrentPreviewSceneChanged":
                var preview = JsonRead.Text(data, "sceneName");
                Announce(s => s with { PreviewScene = preview });
                break;
            case "StudioModeStateChanged":
                var enabled = JsonRead.Bool(data, "studioModeEnabled") ?? false;
                Announce(s => s with { StudioMode = enabled, PreviewScene = enabled ? s.PreviewScene : null });
                if (enabled) ScheduleRefresh();
                break;
            case "SceneItemEnableStateChanged":
                var shown = JsonRead.Bool(data, "sceneItemEnabled");
                PatchItem(data, item => item with { Enabled = shown ?? item.Enabled });
                break;
            case "SceneItemLockStateChanged":
                var locked = JsonRead.Bool(data, "sceneItemLocked");
                PatchItem(data, item => item with { Locked = locked ?? item.Locked });
                break;
            case "SceneItemTransformChanged":
                if (data.TryGetProperty("sceneItemTransform", out var transform) && transform.ValueKind == JsonValueKind.Object)
                {
                    var parsed = ObsTransform.FromJson(transform);
                    PatchItem(data, item => item with { Transform = parsed });
                }

                break;
            case "StreamStudioSourceIssue":
                if (JsonRead.Text(data, "sourceName") is { Length: > 0 } issueSource && JsonRead.Text(data, "kind") is { Length: > 0 } issueKind)
                {
                    if (JsonRead.Bool(data, "cleared") == true)
                    {
                        RemoveSourceIssue(issueSource, issueKind);
                    }
                    else
                    {
                        _ = AddSourceIssueAsync(issueSource, issueKind);
                    }
                }
                break;
            case "InputSettingsChanged":
                // OBS 30.1 and newer say when a source's settings change, so a camera picked (or lost) in OBS's own
                // settings window is checked straight away. Other sources, like text a script keeps updating, are ignored.
                var changed = JsonRead.Text(data, "inputName");
                if (changed is not null && State.Inputs.Any(i => i.UnversionedKind == "dshow_input" && string.Equals(i.Name, changed, StringComparison.Ordinal)))
                {
                    bool beingChecked;
                    lock (_gate)
                    {
                        _checkedCameras.Remove(changed);
                        beingChecked = _camerasBeingChecked.Contains(changed);
                        if (beingChecked) _camerasChangedWhileChecking.Add(changed);
                    }

                    if (!beingChecked) _ = CheckCamerasQuietlyAsync(CameraRecheckDelay);
                }

                break;
            case "CurrentSceneCollectionChanging":
                lock (_gate) _collectionChanging = true;
                Announce(s => s with { Loading = true });
                break;
            case "CurrentSceneCollectionChanged":
            case "CurrentProfileChanged":
                var collectionSwitched = e.EventType == "CurrentSceneCollectionChanged";
                Interlocked.Increment(ref _sessionStamp);
                lock (_gate)
                {
                    _collectionChanging = false;
                    _checkedCameras.Clear();
                    _camerasChangedWhileChecking.Clear();
                    if (collectionSwitched) _drafts.Clear();
                }

                Update(s => s with { MissingCameras = new HashSet<string>(StringComparer.Ordinal), Drafts = collectionSwitched ? DraftsSnapshot(s) : s.Drafts });
                ScheduleRefresh();
                break;
            case "ExitStarted":
                Announce(s => s with { Loading = true, Error = "OBS is closing." });
                break;
            case "SceneNameChanged":
                var oldName = JsonRead.Text(data, "oldSceneName");
                var newName = JsonRead.Text(data, "sceneName");
                Update(s => oldName is not null && string.Equals(s.SelectedScene, oldName, StringComparison.Ordinal) ? s with { SelectedScene = newName } : s);
                ScheduleRefresh();
                break;
            case "SceneCreated":
            case "SceneRemoved":
            case "SceneListChanged":
            case "SceneItemCreated":
            case "SceneItemRemoved":
            case "SceneItemListReindexed":
            case "InputCreated":
            case "InputRemoved":
            case "InputNameChanged":
                ScheduleRefresh();
                break;
        }
    }

    private async Task AddSourceIssueAsync(string sourceName, string kind)
    {
        if (State.SourceIssues.Any(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal) && string.Equals(i.Kind, kind, StringComparison.Ordinal)))
        {
            // Game capture says so every time it retries.
            return;
        }

        var looksLikeCaptureCard = false;
        if (string.Equals(kind, ObsSourceIssue.CameraBusy, StringComparison.Ordinal))
        {
            looksLikeCaptureCard = CaptureDevices.LooksLikeCaptureCard(sourceName);
            try
            {
                var settings = await GetInputSettingsAsync(sourceName, _lifetime.Token).ConfigureAwait(false);
                var device = JsonRead.Text(settings, "video_device_id");
                looksLikeCaptureCard = CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(device)) || looksLikeCaptureCard;
            }
            catch (Exception ex) when (ex is ObsException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        Update(s => s with { SourceIssues = s.SourceIssues.Where(i => !string.Equals(i.SourceName, sourceName, StringComparison.Ordinal) || !string.Equals(i.Kind, kind, StringComparison.Ordinal)).Append(new ObsSourceIssue(sourceName, kind, looksLikeCaptureCard)).ToArray() });
    }

    private void RemoveSourceIssue(string sourceName, string kind)
    {
        if (!State.SourceIssues.Any(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal) && string.Equals(i.Kind, kind, StringComparison.Ordinal)))
        {
            return;
        }

        Update(s => s with { SourceIssues = s.SourceIssues.Where(i => !string.Equals(i.SourceName, sourceName, StringComparison.Ordinal) || !string.Equals(i.Kind, kind, StringComparison.Ordinal)).ToArray() });
    }

    /// <summary>Looks for cameras OBS can't find, in the background. A delay gives OBS a moment to try a new camera first.</summary>
    private async Task CheckCamerasQuietlyAsync(TimeSpan delay)
    {
        try
        {
            var token = _lifetime.Token;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
            await CheckCamerasAsync(false, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't check OBS's cameras.");
        }
    }

    private void PatchItem(JsonElement data, Func<ObsSceneItem, ObsSceneItem> change)
    {
        var sceneName = JsonRead.Text(data, "sceneName");
        var itemId = JsonRead.RoundedInt(data, "sceneItemId");
        if (sceneName is null || itemId is null) return;
        Announce(s => ReplaceItem(s, sceneName, itemId.Value, change));
    }

    /// <summary>
    /// The state with <paramref name="change"/> applied to one scene item. When that changes nothing (OBS repeating a
    /// move that's already in the state, say), it's the same state, so nobody is told about a change that didn't happen.
    /// </summary>
    private static ObsStudioState ReplaceItem(ObsStudioState state, string sceneName, int itemId, Func<ObsSceneItem, ObsSceneItem> change)
    {
        var scene = state.FindScene(sceneName);
        if (scene is null) return state;
        ObsSceneItem[]? items = null;
        for (var i = 0; i < scene.Items.Count; i++)
        {
            var item = scene.Items[i];
            if (item.Id != itemId) continue;
            var changed = change(item);
            if (changed == item) continue;
            items ??= [.. scene.Items];
            items[i] = changed;
        }

        if (items is null) return state;
        var scenes = new ObsScene[state.Scenes.Count];
        for (var i = 0; i < scenes.Length; i++)
        {
            scenes[i] = ReferenceEquals(state.Scenes[i], scene) ? scene with { Items = items } : state.Scenes[i];
        }

        return state with { Scenes = scenes };
    }

    /// <summary>True when no scheduled refresh is waiting or running. Tests use it to start from a settled state.</summary>
    internal bool IsRefreshIdle
    {
        get
        {
            lock (_gate) return !_refreshRunning;
        }
    }

    /// <summary>Queues a full refresh; bursts of OBS events become one refresh.</summary>
    internal void ScheduleRefresh()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _refreshQueued = true;
            if (_refreshRunning) return;
            _refreshRunning = true;
        }

        _ = Task.Run(RefreshLoopAsync);
    }

    private async Task RefreshLoopAsync()
    {
        var token = _lifetime.Token;
        while (true)
        {
            try
            {
                await Task.Delay(RefreshDebounce, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_gate) _refreshRunning = false;
                return;
            }

            lock (_gate)
            {
                if (!_refreshQueued || _disposed)
                {
                    _refreshRunning = false;
                    return;
                }

                _refreshQueued = false;
                if (_collectionChanging)
                {
                    _refreshRunning = false;
                    return;
                }
            }

            try
            {
                await RefreshCoreAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                lock (_gate) _refreshRunning = false;
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't refresh scenes from OBS.");
            }
        }
    }

    private async Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        if (!_obs.IsConnected)
        {
            Update(s => ObsStudioState.Disconnected(OverlayName) with { SelectedScene = s.SelectedScene, FollowProgram = s.FollowProgram });
            return;
        }

        int generation;
        long ticket;
        long since;
        lock (_gate)
        {
            generation = _generation;
            ticket = ++_refreshTicket;
            since = _announcedSeq;
            _refreshesReading.Add(since);
        }

        try
        {
            var first = await _obs.RequestBatchAsync(
            [
                new GetSceneList(),
                new GetStudioModeEnabled(),
                new GetVideoSettings(),
                new GetInputList(),
            ], false, cancellationToken).ConfigureAwait(false);

            var sceneList = Expect(first[0]);
            var studioMode = first[1].Success && JsonRead.Bool(first[1].ResponseData, "studioModeEnabled") == true;
            var video = first[2].Success ? ObsVideoSettings.FromJson(first[2].ResponseData) : null;
            var overlayName = OverlayName;
            var inputs = first[3].Success ? ParseInputs(first[3].ResponseData, overlayName) : State.Inputs;

            var names = new List<(string Name, int Index)>();
            if (sceneList.TryGetProperty("scenes", out var scenes) && scenes.ValueKind == JsonValueKind.Array)
            {
                foreach (var scene in scenes.EnumerateArray())
                {
                    if (JsonRead.Text(scene, "sceneName") is { } name) names.Add((name, JsonRead.RoundedInt(scene, "sceneIndex") ?? names.Count));
                }
            }

            // OBS lists scenes bottom-up; its UI (and Stream Studio) shows them top-down.
            names.Sort((a, b) => b.Index.CompareTo(a.Index));
            // Always read these from GetSceneList: obs-websocket 5.2.3 (OBS 29) crashes OBS on GetCurrentProgramScene
            // when no scene is on air, which happens in Studio Mode right after a new scene collection is made.
            var program = JsonRead.Text(sceneList, "currentProgramSceneName");
            var preview = studioMode ? JsonRead.Text(sceneList, "currentPreviewSceneName") : null;

            var itemResults = names.Count == 0
                ? []
                : await _obs.RequestBatchAsync(names.Select(n => new ObsBatchRequest(new GetSceneItemList(n.Name))).ToArray(), false, cancellationToken).ConfigureAwait(false);
            var blankName = _settings.Current.BlankSceneName;
            var blankHasNoFilters = false;
            if (IsManagedBlankName(blankName) && names.Any(n => string.Equals(n.Name, blankName, StringComparison.Ordinal)))
            {
                var filters = await _obs.RequestBatchAsync(
                    [new ObsBatchRequest(new GetSourceFilterList(blankName!))], false, cancellationToken).ConfigureAwait(false);
                blankHasNoFilters = filters.Count > 0 && filters[0].Success && HasNoFilters(filters[0].ResponseData);
            }
            var parsedScenes = new List<ObsScene>(names.Count);
            for (var i = 0; i < names.Count; i++)
            {
                var items = i < itemResults.Count && itemResults[i].Success ? ParseItems(itemResults[i].ResponseData, overlayName) : [];
                if (blankHasNoFilters && string.Equals(names[i].Name, blankName, StringComparison.Ordinal)
                    && i < itemResults.Count && itemResults[i].Success
                    && itemResults[i].ResponseData.TryGetProperty("sceneItems", out var blankItems)
                    && blankItems.ValueKind == JsonValueKind.Array && blankItems.GetArrayLength() == 0)
                    continue;
                parsedScenes.Add(new ObsScene(names[i].Name, names[i].Index, items));
            }

            var cameraProblem = await TurnCamerasOffAtStartAsync(parsedScenes, generation, cancellationToken).ConfigureAwait(false);
            var applied = ApplyRefresh(generation, ticket, since, s =>
            {
                var selected = s.SelectedScene is not null && parsedScenes.Any(p => p.Name == s.SelectedScene) ? s.SelectedScene : null;
                var inputNames = new HashSet<string>(inputs.Select(i => i.Name), StringComparer.Ordinal);
                var missing = new HashSet<string>(s.MissingCameras.Where(inputNames.Contains), StringComparer.Ordinal);
                return s with
                {
                    Connected = true,
                    Loading = false,
                    Error = null,
                    Scenes = parsedScenes,
                    ProgramScene = program,
                    PreviewScene = preview,
                    StudioMode = studioMode,
                    Inputs = inputs,
                    Video = video ?? s.Video,
                    SelectedScene = selected,
                    FollowProgram = selected is null,
                    MissingCameras = missing,
                    SourceIssues = s.SourceIssues.Where(i => inputNames.Contains(i.SourceName)).ToArray(),
                    OverlaySourceName = overlayName,
                    Capabilities = _obs.Capabilities,
                    Drafts = DraftsSnapshot(s),
                    CameraProblem = cameraProblem,
                };
            });
            if (!applied) return;

            if (cameraProblem is not null) _ = RetryRefreshLaterAsync();

            // New cameras are checked once per connection, so this is usually no requests at all.
            Task.Run(() => CheckCamerasQuietlyAsync(TimeSpan.Zero), CancellationToken.None).FireAndLog(_logger, "CheckCamerasQuietlyAsync");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_gate)
            {
                if (generation != _generation || ticket < _appliedRefreshTicket) return;
            }

            Update(s => s with { Loading = false, Error = "Couldn't read your scenes from OBS. Trying again soon." });
            _logger.LogDebug(ex, "Refreshing OBS scenes failed.");
            if (_obs.IsConnected) _ = RetryRefreshLaterAsync();
        }
        finally
        {
            lock (_gate)
            {
                _refreshesReading.Remove(since);
                var oldest = _refreshesReading.Count == 0 ? long.MaxValue : _refreshesReading.Min();
                _announced.RemoveAll(a => a.Seq <= oldest);
            }
        }
    }

    /// <summary>
    /// Cameras are hidden before the first scene snapshot of each engine session is published. Only an explicit
    /// later change can show one, so reconnects and scene-collection changes cannot turn a camera back on by themselves.
    /// </summary>
    private async Task<string?> TurnCamerasOffAtStartAsync(List<ObsScene> scenes, int generation, CancellationToken cancellationToken)
    {
        if (Interlocked.Read(ref _camerasOffGeneration) == generation) return null;

        await _cameraStartGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (generation != _generation) return null;
                if (_camerasOffGeneration == generation) return null;
            }

            var cameras = scenes
                .SelectMany((scene, sceneIndex) => scene.Items
                    .Where(item => item.Kind == ObsSourceKind.Camera && item.Enabled && !State.IsDraft(item.SourceName))
                    .Select(item => (SceneIndex: sceneIndex, Scene: scene.Name, Item: item)))
                .ToArray();
            if (cameras.Length == 0)
            {
                lock (_gate)
                {
                    if (generation == _generation) _camerasOffGeneration = generation;
                }

                return null;
            }

            var results = await _obs.RequestBatchAsync(
                cameras.Select(camera => new ObsBatchRequest(new SetSceneItemEnabled(camera.Scene, camera.Item.Id, false))).ToArray(),
                false,
                cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation != _generation) return null;
            }

            var failed = 0;
            for (var i = 0; i < cameras.Length; i++)
            {
                if (i >= results.Count || !results[i].Success)
                {
                    failed++;
                    continue;
                }

                var camera = cameras[i];
                Confirm(s => ReplaceItem(s, camera.Scene, camera.Item.Id, item => item with { Enabled = false }));
                var items = scenes[camera.SceneIndex].Items
                    .Select(item => item.Id == camera.Item.Id ? item with { Enabled = false } : item)
                    .ToArray();
                scenes[camera.SceneIndex] = scenes[camera.SceneIndex] with { Items = items };
            }

            if (failed == 0)
            {
                lock (_gate)
                {
                    if (generation == _generation) _camerasOffGeneration = generation;
                }

                return null;
            }

            _logger.LogWarning("{CameraCount} camera source(s) could not be turned off at engine start.", failed);
            return CameraStartProblem;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Camera sources could not be turned off at engine start.");
            return CameraStartProblem;
        }
        finally
        {
            _cameraStartGate.Release();
        }
    }

    /// <summary>
    /// Shows what a refresh read, unless OBS reconnected or a newer refresh already finished. Changes OBS announced
    /// after the refresh started are applied again on top, since what it read may be from before them.
    /// </summary>
    private bool ApplyRefresh(int generation, long ticket, long since, Func<ObsStudioState, ObsStudioState> change)
    {
        bool changed;
        lock (_gate)
        {
            if (generation != _generation || ticket < _appliedRefreshTicket) return false;
            _appliedRefreshTicket = ticket;
            var next = change(_state);
            foreach (var (seq, announced) in _announced)
            {
                if (seq > since) next = announced(next);
            }

            changed = next != _state;
            _state = next;
        }

        if (changed) RaiseStateChanged();
        return true;
    }

    private async Task RetryRefreshLaterAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), _lifetime.Token).ConfigureAwait(false);
            ScheduleRefresh();
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal static IReadOnlyList<ObsInputInfo> ParseInputs(JsonElement response, string overlayName)
    {
        var result = new List<ObsInputInfo>();
        if (!response.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array) return result;
        foreach (var input in inputs.EnumerateArray())
        {
            var name = JsonRead.Text(input, "inputName");
            if (name is null) continue;
            var kind = JsonRead.Text(input, "inputKind") ?? string.Empty;
            var unversioned = JsonRead.Text(input, "unversionedInputKind") ?? ObsSources.Unversioned(kind);
            result.Add(new ObsInputInfo(name, kind, unversioned, ObsSources.KindOf(unversioned, name, overlayName)));
        }

        return result;
    }

    internal static IReadOnlyList<ObsSceneItem> ParseItems(JsonElement response, string overlayName)
    {
        var result = new List<ObsSceneItem>();
        if (!response.TryGetProperty("sceneItems", out var items) || items.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in items.EnumerateArray())
        {
            var id = JsonRead.RoundedInt(item, "sceneItemId");
            var name = JsonRead.Text(item, "sourceName");
            if (id is null || name is null) continue;
            var inputKind = JsonRead.Text(item, "inputKind");
            var isGroup = JsonRead.Bool(item, "isGroup") ?? false;
            var sourceType = JsonRead.Text(item, "sourceType");
            var transform = item.TryGetProperty("sceneItemTransform", out var t) && t.ValueKind == JsonValueKind.Object ? ObsTransform.FromJson(t) : ObsTransform.Identity;
            result.Add(new ObsSceneItem(
                id.Value,
                name,
                inputKind,
                ObsSources.KindOf(inputKind, name, overlayName, sourceType, isGroup),
                JsonRead.RoundedInt(item, "sceneItemIndex") ?? result.Count,
                JsonRead.Bool(item, "sceneItemEnabled") ?? true,
                JsonRead.Bool(item, "sceneItemLocked") ?? false,
                isGroup,
                transform));
        }

        result.Sort((a, b) => b.Index.CompareTo(a.Index));
        return result;
    }

    private static JsonElement Expect(ObsBatchResult result) =>
        result.Success ? result.ResponseData : throw new ObsRequestException(result.RequestType, result.Code, result.Comment);

    private void Update(Func<ObsStudioState, ObsStudioState> change, bool announcedByObs = false)
    {
        bool changed;
        lock (_gate)
        {
            if (announcedByObs && _refreshesReading.Count > 0) _announced.Add((++_announcedSeq, change));
            var next = change(_state);
            changed = !ReferenceEquals(next, _state) && next != _state;
            _state = next;
        }

        if (changed) RaiseStateChanged();
    }

    /// <summary>Applies a change OBS announced, and keeps it for any refresh still reading (see <see cref="ApplyRefresh"/>).</summary>
    private void Announce(Func<ObsStudioState, ObsStudioState> change) => Update(change, announcedByObs: true);

    /// <summary>
    /// Applies a move OBS just made. OBS only announces moves while something watches them (see <see cref="WatchTransforms"/>),
    /// so this keeps the move for any refresh still reading, as <see cref="Announce"/> does: a refresh that read before
    /// the move would otherwise put the item back, and Undo would think it was already there.
    /// </summary>
    private void Confirm(Func<ObsStudioState, ObsStudioState> change) => Update(change, announcedByObs: true);

    /// <summary>The wizard's helpers as state (call with <see cref="_gate"/> held, as Update does); keeps the old set when nothing changed.</summary>
    private IReadOnlySet<string> DraftsSnapshot(ObsStudioState current) =>
        current.Drafts.Count == _drafts.Count && _drafts.All(current.Drafts.Contains) ? current.Drafts : new HashSet<string>(_drafts, StringComparer.Ordinal);

    private void PublishDrafts() => Update(s => s with { Drafts = DraftsSnapshot(s) });

    private void RaiseStateChanged() => SafeEvents.Raise(StateChanged, this, _logger, LogLevel.Debug, "A Studio listener failed.");

    private void RequireConnected()
    {
        if (!_obs.IsConnected) throw new ObsException("OBS isn't connected.");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _obs.Connected -= OnConnected;
        _obs.Disconnected -= OnDisconnected;
        _obs.EventReceived -= OnObsEvent;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
