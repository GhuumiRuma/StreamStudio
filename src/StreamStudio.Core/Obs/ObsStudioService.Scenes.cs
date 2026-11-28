using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    /// <summary>The plain reason a scene viewers are watching can't be deleted.</summary>
    internal const string SceneOnStream = "Viewers are seeing this scene right now. Switch to another scene first, then delete it.";
    private const string BlankScenePrefix = "Stream Studio blank ";
    private readonly SemaphoreSlim _sceneSwitchGate = new(1, 1);
    private static bool IsManagedBlankName(string? name) =>
        name is not null && name.StartsWith(BlankScenePrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[BlankScenePrefix.Length..], "N", out _);
    private static bool HasNoFilters(JsonElement data) =>
        data.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Array && filters.GetArrayLength() == 0;

    public async Task SwitchToSceneAsync(string sceneName, CancellationToken cancellationToken = default)
    {
        await _sceneSwitchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await SetProgramAsync(sceneName, cancellationToken).ConfigureAwait(false); }
        finally { _sceneSwitchGate.Release(); }
    }

    public async Task ToggleOutputSceneAsync(string sceneName, CancellationToken cancellationToken = default)
    {
        await _sceneSwitchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireConnected();
            var generation = SessionGeneration;
            var list = await _obs.RequestAsync("GetSceneList", cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureSceneSession(generation);
            if (!string.Equals(ObsSources.ReadString(list, "currentProgramSceneName"), sceneName, StringComparison.Ordinal))
            {
                await SetProgramAsync(sceneName, cancellationToken, generation).ConfigureAwait(false);
                return;
            }

            var blank = _settings.Current.BlankSceneName;
            if (!IsManagedBlankName(blank))
            {
                blank = BlankScenePrefix + Guid.NewGuid().ToString("N");
                _settings.Update(s => s.BlankSceneName = blank);
            }

            if (!list.TryGetProperty("scenes", out var scenes) || scenes.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Couldn't check the scenes. Try again.");
            var exists = scenes.EnumerateArray().Any(s => string.Equals(ObsSources.ReadString(s, "sceneName"), blank, StringComparison.Ordinal));
            EnsureSceneSession(generation);
            if (!exists)
            {
                await _obs.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = blank }, cancellationToken).ConfigureAwait(false);
            }

            EnsureSceneSession(generation);
            var items = await _obs.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = blank }, cancellationToken).ConfigureAwait(false);
            if (!items.TryGetProperty("sceneItems", out var sceneItems) || sceneItems.ValueKind != JsonValueKind.Array || sceneItems.GetArrayLength() != 0)
                throw new InvalidOperationException("The blank scene is no longer empty. Empty it before turning a scene off.");

            var filters = await _obs.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = blank }, cancellationToken).ConfigureAwait(false);
            if (!HasNoFilters(filters))
                throw new InvalidOperationException("The blank scene has effects. Remove them before turning a scene off.");

            list = await _obs.RequestAsync("GetSceneList", cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureSceneSession(generation);
            if (!string.Equals(ObsSources.ReadString(list, "currentProgramSceneName"), sceneName, StringComparison.Ordinal))
                throw new InvalidOperationException("The showing scene changed. Try again.");

            await SetProgramAsync(blank!, cancellationToken, generation).ConfigureAwait(false);
            ScheduleRefresh();
        }
        finally { _sceneSwitchGate.Release(); }
    }

    private void EnsureSceneSession(long generation)
    {
        RequireConnected();
        lock (_gate)
        {
            if (_collectionChanging || generation != SessionGeneration)
                throw new InvalidOperationException("The scene collection changed. Try again.");
        }
    }

    private async Task SetProgramAsync(string sceneName, CancellationToken cancellationToken, long? expectedGeneration = null)
    {
        RequireConnected();
        var generation = expectedGeneration ?? SessionGeneration;
        EnsureSceneSession(generation);
        await _obs.RequestAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = sceneName }, cancellationToken).ConfigureAwait(false);
        EnsureSceneSession(generation);
        Announce(s => s with { ProgramScene = sceneName, SelectedScene = null, FollowProgram = true });
    }

    /// <summary>
    /// The scene viewers see right now, asked of the engine (never the local picture, which a refresh can leave behind).
    /// Read from GetSceneList: GetCurrentProgramScene crashes OBS 29.
    /// </summary>
    private async Task<string?> LiveSceneAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = await _obs.RequestAsync("GetSceneList", cancellationToken: cancellationToken).ConfigureAwait(false);
            if (ObsSources.ReadString(list, "currentProgramSceneName") is { } live)
            {
                if (!string.Equals(live, State.ProgramScene, StringComparison.Ordinal)) Announce(s => s with { ProgramScene = live });
                return live;
            }
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't ask which scene viewers see: {Message}", ex.Message);
        }

        return State.ProgramScene;
    }

    public async Task<ObsSceneTransitionState> GetSceneTransitionsAsync(CancellationToken cancellationToken = default)
    {
        RequireConnected();
        if (!State.Capabilities.Supports("GetSceneTransitionList"))
        {
            return ObsSceneTransitionState.Empty;
        }

        var response = await _obs.RequestAsync("GetSceneTransitionList", cancellationToken: cancellationToken).ConfigureAwait(false);
        var transitions = new List<ObsSceneTransition>();
        if (response.TryGetProperty("transitions", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in list.EnumerateArray())
            {
                var name = ObsSources.ReadString(value, "transitionName");
                if (string.IsNullOrWhiteSpace(name) || transitions.Any(item => item.Name == name))
                {
                    continue;
                }

                transitions.Add(new ObsSceneTransition(name, ObsSources.ReadString(value, "transitionKind") ?? name));
            }
        }

        var currentName = ObsSources.ReadString(response, "currentSceneTransitionName");
        int? duration = null;
        if (State.Capabilities.Supports("GetCurrentSceneTransition"))
        {
            var current = await _obs.RequestAsync("GetCurrentSceneTransition", cancellationToken: cancellationToken).ConfigureAwait(false);
            var reportedDuration = ObsSources.ReadInt(current, "transitionDuration");
            if (reportedDuration is >= 1)
            {
                duration = Math.Clamp(reportedDuration.Value, 50, 20_000);
            }
        }

        return new ObsSceneTransitionState(currentName, duration, transitions);
    }

    public async Task SetSceneTransitionAsync(string transitionName, int durationMs, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        if (string.IsNullOrWhiteSpace(transitionName))
        {
            throw new ArgumentException("Pick a scene transition.", nameof(transitionName));
        }

        if (!State.Capabilities.Supports("SetCurrentSceneTransition"))
        {
            throw new InvalidOperationException("This video engine can't change scene transitions.");
        }

        await _obs.RequestAsync(
            "SetCurrentSceneTransition",
            new JsonObject { ["transitionName"] = transitionName.Trim() },
            cancellationToken).ConfigureAwait(false);
        if (State.Capabilities.Supports("SetCurrentSceneTransitionDuration"))
        {
            await _obs.RequestAsync(
                "SetCurrentSceneTransitionDuration",
                new JsonObject { ["transitionDuration"] = Math.Clamp(durationMs, 50, 20_000) },
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetStudioModeAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetStudioModeEnabled", new JsonObject { ["studioModeEnabled"] = enabled }, cancellationToken).ConfigureAwait(false);
        Announce(s => s with { StudioMode = enabled, PreviewScene = enabled ? s.PreviewScene : null });
        ScheduleRefresh();
    }

    public async Task<string> AddSceneAsync(string sceneName, bool includeOverlay, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var name = ValidateNewName(sceneName);
        await _obs.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = name }, cancellationToken).ConfigureAwait(false);
        if (includeOverlay)
        {
            try
            {
                await AddOverlayItemAsync(name, State.OverlayExists, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't add the overlay to the new scene: {Message}", ex.Message);
            }
        }

        await RefreshAfterChangeAsync(cancellationToken).ConfigureAwait(false);
        return name;
    }

    public async Task RenameSceneAsync(string sceneName, string newName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var name = ValidateNewName(newName, sceneName);
        if (string.Equals(name, sceneName, StringComparison.Ordinal)) return;
        await _obs.RequestAsync("SetSceneName", new JsonObject { ["sceneName"] = sceneName, ["newSceneName"] = name }, cancellationToken).ConfigureAwait(false);
        // Announced, not just updated: a refresh that read before the rename must not bring the old name back, and
        // the next change (undoing this rename, say) must see the new name straight away.
        Announce(s => s with
        {
            Scenes = s.Scenes.Select(x => string.Equals(x.Name, sceneName, StringComparison.Ordinal) ? x with { Name = name } : x).ToArray(),
            SelectedScene = string.Equals(s.SelectedScene, sceneName, StringComparison.Ordinal) ? name : s.SelectedScene,
            ProgramScene = string.Equals(s.ProgramScene, sceneName, StringComparison.Ordinal) ? name : s.ProgramScene,
            PreviewScene = string.Equals(s.PreviewScene, sceneName, StringComparison.Ordinal) ? name : s.PreviewScene,
        });
        ScheduleRefresh();
    }

    public async Task<string> DuplicateSceneAsync(string sceneName, string newName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var source = State.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        var name = ValidateNewName(newName);
        await _obs.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = name }, cancellationToken).ConfigureAwait(false);

        // Bottom first: each copy lands on top, so the stacking order stays the same. The copies show the same
        // sources (a camera stays one camera); DuplicateSceneItem keeps position, size, crop and show/hide.
        foreach (var item in source.Items.OrderBy(i => i.Index))
        {
            if (item.IsGroup) continue;
            try
            {
                var copy = await _obs.RequestAsync("DuplicateSceneItem", new JsonObject
                {
                    ["sceneName"] = sceneName,
                    ["sceneItemId"] = item.Id,
                    ["destinationSceneName"] = name,
                }, cancellationToken).ConfigureAwait(false);
                if (item.Locked && ObsSources.ReadInt(copy, "sceneItemId") is { } copyId)
                {
                    await _obs.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = name, ["sceneItemId"] = copyId, ["sceneItemLocked"] = true }, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't copy one source into the duplicated scene: {Message}", ex.Message);
            }
        }

        await RefreshAfterChangeAsync(cancellationToken).ConfigureAwait(false);
        return name;
    }

    public async Task<ObsSceneRecipe> RemoveSceneAsync(string sceneName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        // What was just added may not be read yet; a scene is captured whole, so it must be up to date first.
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        var state = State;
        var scene = state.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        if (state.Scenes.Any(s => !ReferenceEquals(s, scene) && s.Items.Any(i => string.Equals(i.SourceName, sceneName, StringComparison.Ordinal))))
        {
            throw new InvalidOperationException("Another scene shows this scene inside it. Take it out there first, then delete it.");
        }

        // A scene inside a group is in no scene list; when that can't be read, deleting is refused rather than risked.
        var inGroups = await SourcesUsedInGroupsAsync(state, cancellationToken).ConfigureAwait(false);
        if (inGroups is null || inGroups.Contains(sceneName))
        {
            throw new InvalidOperationException("Another scene shows this scene inside it. Take it out there first, then delete it.");
        }

        if (state.Scenes.Count <= 1) throw new InvalidOperationException("You need at least one scene, so this one can't be deleted.");
        if (string.Equals(await LiveSceneAsync(cancellationToken).ConfigureAwait(false), sceneName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(SceneOnStream);
        }

        var recipe = await CaptureSceneAsync(state, scene, cancellationToken).ConfigureAwait(false);
        await _obs.RequestAsync("RemoveScene", new JsonObject { ["sceneName"] = sceneName }, cancellationToken).ConfigureAwait(false);
        // Every input was captured; only those OBS really deleted with the scene stay in the recipe.
        // The scene is already gone, so the check is best effort; every captured input stays in the recipe as a backup.
        HashSet<string> gone;
        try
        {
            gone = await GoneInputsAsync(recipe.Items.Where(i => i.Input is not null).Select(i => i.SourceName).ToArray(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't ask which sources went with the deleted scene: {Message}", ex.Message);
            gone = [];
        }

        recipe = recipe with { Items = recipe.Items.Select(i => i.Input is null ? i : i with { Backup = i.Input, Input = gone.Contains(i.SourceName) ? i.Input : null }).ToArray() };
        // Kept for any refresh still reading: one that listed the scene before it went must not bring it back.
        // OBS deletes the inputs only this scene used, so a restore straight after must create them again.
        var deleted = recipe.Items.Where(i => i.Input is not null).Select(i => i.SourceName).ToHashSet(StringComparer.Ordinal);
        Announce(s => s with
        {
            Inputs = s.Inputs.Where(x => !deleted.Contains(x.Name)).ToArray(),
            Scenes = s.Scenes.Where(x => !string.Equals(x.Name, sceneName, StringComparison.Ordinal)).ToArray(),
            SelectedScene = string.Equals(s.SelectedScene, sceneName, StringComparison.Ordinal) ? null : s.SelectedScene,
            FollowProgram = string.Equals(s.SelectedScene, sceneName, StringComparison.Ordinal) || s.FollowProgram,
        });
        ScheduleRefresh();
        return recipe;
    }

    public Task RestoreSceneAsync(ObsSceneRecipe recipe, CancellationToken cancellationToken = default) =>
        RestoreSceneAsync(recipe, new ObsSceneRestore(recipe?.Items.Count ?? 0), cancellationToken);

    public async Task<string> RestoreSceneAsync(ObsSceneRecipe recipe, ObsSceneRestore progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(progress);
        RequireConnected();
        if (progress.Name is not null && !await StillHoldsAsync(recipe, progress, cancellationToken).ConfigureAwait(false))
        {
            // She made her own scene of that name meanwhile; the half-restored one is not hers to add to.
            progress.Name = null;
            Array.Clear(progress.ItemIds);
            foreach (var part in progress.Parts)
            {
                part.Id = 0;
                part.InputReady = false;
            }
        }

        if (progress.Name is null)
        {
            // A name a half-done earlier try made is reused; otherwise a taken name gets a free one.
            var name = AllNames(State).Contains(recipe.Name) ? ObsSources.UniqueName(recipe.Name, AllNames(State)) : recipe.Name;
            await _obs.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = name }, cancellationToken).ConfigureAwait(false);
            progress.Name = name;
            Array.Clear(progress.ItemIds);
        }

        var used = progress.Name;
        Exception? first = null;
        for (var i = 0; i < recipe.Items.Count; i++)
        {
            if (progress.ItemIds[i] != 0) continue;
            try
            {
                progress.ItemIds[i] = await RestoreItemCoreAsync(recipe.Items[i] with { SceneName = used }, setIndex: false, progress.Parts[i], cancellationToken, show: false).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException or InvalidOperationException)
            {
                _logger.LogInformation("Couldn't put one source back into the restored scene: {Message}", ex.Message);
                first ??= ex;
            }
        }

        // Items put back on a retry were made last; the whole scene is put in the recipe's order, so a camera never ends up under a full-screen background.
        try
        {
            var order = new List<ObsBatchRequest>();
            var rank = 0;
            for (var i = 0; i < recipe.Items.Count; i++)
            {
                if (progress.ItemIds[i] == 0) continue;
                order.Add(new("SetSceneItemIndex", new JsonObject { ["sceneName"] = used, ["sceneItemId"] = progress.ItemIds[i], ["sceneItemIndex"] = rank++ }));
            }

            if (order.Count > 1) await RequireAllAsync(order, cancellationToken).ConfigureAwait(false);
            var show = new List<ObsBatchRequest>();
            for (var i = 0; i < recipe.Items.Count; i++)
            {
                if (progress.ItemIds[i] != 0 && recipe.Items[i].Enabled) show.Add(new("SetSceneItemEnabled", new JsonObject { ["sceneName"] = used, ["sceneItemId"] = progress.ItemIds[i], ["sceneItemEnabled"] = true }));
            }

            if (show.Count > 0) await RequireAllAsync(show, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't put the restored sources back in order: {Message}", ex.Message);
            first ??= ex;
        }

        // Shown last for items waiting on their order; none were shown before, so viewers never see a half-built scene.
        await RefreshAfterChangeAsync(cancellationToken).ConfigureAwait(false);
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        return used;
    }

    /// <summary>True when the scene an earlier try made is still there and still holds only what that try put in it.</summary>
    private async Task<bool> StillHoldsAsync(ObsSceneRecipe recipe, ObsSceneRestore progress, CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        var scene = State.FindScene(progress.Name!);
        if (scene is null) return false;
        var made = 0;
        for (var i = 0; i < progress.Parts.Length; i++)
        {
            var id = progress.Parts[i].Id;
            if (id == 0) continue;
            made++;
            if (!scene.Items.Any(x => x.Id == id && string.Equals(x.SourceName, recipe.Items[i].SourceName, StringComparison.Ordinal))) return false;
        }

        return scene.Items.Count == made;
    }

    private async Task<ObsSceneRecipe> CaptureSceneAsync(ObsStudioState state, ObsScene scene, CancellationToken cancellationToken)
    {
        var bottomFirst = scene.Items.OrderBy(i => i.Index).ToArray();
        var orphans = bottomFirst
            .Where(i => !i.IsGroup)
            .Select(i => i.SourceName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var inputs = await CaptureInputsAsync(orphans, cancellationToken).ConfigureAwait(false);
        var restored = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<ObsItemRecipe>();
        var skipped = new List<string>();
        foreach (var item in bottomFirst)
        {
            if (item.IsGroup)
            {
                skipped.Add(item.SourceName);
                continue;
            }

            // Only the first copy recreates a deleted input; later copies reference it.
            var input = restored.Add(item.SourceName) ? inputs.GetValueOrDefault(item.SourceName) : null;
            items.Add(await CaptureItemSettingsAsync(new ObsItemRecipe(scene.Name, item.SourceName, item.Index, item.Enabled, item.Locked, item.Transform, input) { ItemId = item.Id }, item.Id, cancellationToken).ConfigureAwait(false));
        }

        return new ObsSceneRecipe(scene.Name, items, skipped);
    }

    /// <summary>Kind, settings, filters and audio of inputs OBS is about to delete, so undo can recreate them.</summary>
    private async Task<Dictionary<string, ObsInputRecipe>> CaptureInputsAsync(IReadOnlyList<string> inputNames, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ObsInputRecipe>(StringComparer.Ordinal);
        if (inputNames.Count == 0) return result;
        var requests = new List<ObsBatchRequest>(inputNames.Count * 5);
        foreach (var name in inputNames)
        {
            requests.Add(new("GetInputSettings", new JsonObject { ["inputName"] = name }));
            requests.Add(new("GetSourceFilterList", new JsonObject { ["sourceName"] = name }));
            requests.Add(new("GetInputVolume", new JsonObject { ["inputName"] = name }));
            requests.Add(new("GetInputMute", new JsonObject { ["inputName"] = name }));
            requests.Add(new("GetInputAudioMonitorType", new JsonObject { ["inputName"] = name }));
        }

        var results = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < inputNames.Count; i++)
        {
            var at = i * 5;
            if (at + 4 >= results.Count || !results[at].Success) continue;
            var settingsResponse = results[at].ResponseData;
            var kind = ObsSources.ReadString(settingsResponse, "inputKind") ?? State.FindInput(inputNames[i])?.Kind;
            if (string.IsNullOrEmpty(kind)) continue;
            var settings = settingsResponse.TryGetProperty("inputSettings", out var s) ? s.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
            var filters = new List<ObsFilterRecipe>();
            if (results[at + 1].Success && results[at + 1].ResponseData.TryGetProperty("filters", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var filter in list.EnumerateArray())
                {
                    var filterName = ObsSources.ReadString(filter, "filterName");
                    var filterKind = ObsSources.ReadString(filter, "filterKind");
                    if (filterName is null || filterKind is null) continue;
                    var filterSettings = filter.TryGetProperty("filterSettings", out var fs) ? fs.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
                    filters.Add(new ObsFilterRecipe(filterName, filterKind, ObsSources.ReadBool(filter, "filterEnabled") ?? true, filterSettings));
                }
            }

            result[inputNames[i]] = new ObsInputRecipe(
                inputNames[i],
                kind,
                settings,
                filters,
                results[at + 2].Success ? ObsSources.ReadDouble(results[at + 2].ResponseData, "inputVolumeMul") : null,
                results[at + 3].Success ? ObsSources.ReadBool(results[at + 3].ResponseData, "inputMuted") : null,
                results[at + 4].Success ? ObsSources.ReadString(results[at + 4].ResponseData, "monitorType") : null);
        }

        return result;
    }

    private async Task<int> RestoreItemCoreAsync(ObsItemRecipe recipe, bool setIndex, ObsItemRestore? part, CancellationToken cancellationToken, bool show = true)
    {
        part ??= new ObsItemRestore();
        if (part.Id > 0 && State.FindScene(recipe.SceneName)?.Items.Any(i => i.Id == part.Id && string.Equals(i.SourceName, recipe.SourceName, StringComparison.Ordinal)) != true)
        {
            // What the first try made has gone; start this item afresh.
            part.Id = 0;
            part.InputReady = false;
        }

        int itemId;
        if (part.Id > 0)
        {
            itemId = part.Id;
            if (recipe.Input is { } resumed && !part.InputReady) await ApplyInputExtrasAsync(resumed, cancellationToken).ConfigureAwait(false);
            part.InputReady = true;
        }
        else if ((recipe.Input ?? recipe.Backup) is { } input && await MustCreateInputAsync(input, recipe.Input is not null, cancellationToken).ConfigureAwait(false))
        {
            var created = await _obs.RequestAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = recipe.SceneName,
                ["inputName"] = input.Name,
                ["inputKind"] = input.Kind,
                ["inputSettings"] = ToNode(input.Settings),
                ["sceneItemEnabled"] = false,
            }, cancellationToken).ConfigureAwait(false);
            itemId = ObsSources.ReadInt(created, "sceneItemId") ?? throw new ObsException("OBS didn't say where it put the source.");
            part.Id = itemId;
            await ApplyInputExtrasAsync(input, cancellationToken).ConfigureAwait(false);
            part.InputReady = true;
        }
        else
        {
            var created = await _obs.RequestAsync("CreateSceneItem", new JsonObject
            {
                ["sceneName"] = recipe.SceneName,
                ["sourceName"] = recipe.SourceName,
                ["sceneItemEnabled"] = false,
            }, cancellationToken).ConfigureAwait(false);
            itemId = ObsSources.ReadInt(created, "sceneItemId") ?? throw new ObsException("OBS didn't say where it put the source.");
            part.Id = itemId;
        }

        var follow = new List<ObsBatchRequest>
        {
            new("SetSceneItemTransform", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId, ["sceneItemTransform"] = recipe.Transform.ToRequestJson() }),
        };
        if (setIndex) follow.Add(new("SetSceneItemIndex", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId, ["sceneItemIndex"] = Math.Max(0, recipe.Index) }));
        if (recipe.Locked) follow.Add(new("SetSceneItemLocked", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId, ["sceneItemLocked"] = true }));
        await RequireAllAsync(follow, cancellationToken).ConfigureAwait(false);
        await ApplyItemSettingsAsync(recipe, itemId, cancellationToken).ConfigureAwait(false);
        // Shown last, so viewers never see it half set up.
        if (recipe.Enabled && show)
        {
            await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);
        }

        return itemId;
    }

    /// <summary>True when the input has to be made again: it is missing (after a refresh). Something of another kind in its name refuses.</summary>
    private async Task<bool> MustCreateInputAsync(ObsInputRecipe input, bool own, CancellationToken cancellationToken)
    {
        if (!own) await RefreshAsync(cancellationToken).ConfigureAwait(false);
        var there = State.FindInput(input.Name);
        if (there is null) return true;
        if (own) return false;
        if (!string.Equals(ObsSources.Unversioned(there.Kind ?? ""), ObsSources.Unversioned(input.Kind), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Something else is called “{input.Name}”.");
        }

        return false;
    }

    private async Task ApplyInputExtrasAsync(ObsInputRecipe input, CancellationToken cancellationToken)
    {
        var extras = new List<ObsBatchRequest>();
        foreach (var filter in input.Filters)
        {
            extras.Add(new("CreateSourceFilter", new JsonObject { ["sourceName"] = input.Name, ["filterName"] = filter.Name, ["filterKind"] = filter.Kind, ["filterSettings"] = ToNode(filter.Settings) }));
            if (!filter.Enabled) extras.Add(new("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = input.Name, ["filterName"] = filter.Name, ["filterEnabled"] = false }));
        }

        if (input.VolumeMul is { } volume) extras.Add(new("SetInputVolume", new JsonObject { ["inputName"] = input.Name, ["inputVolumeMul"] = Math.Clamp(volume, 0, 20) }));
        if (input.Muted is { } muted) extras.Add(new("SetInputMute", new JsonObject { ["inputName"] = input.Name, ["inputMuted"] = muted }));
        if (!string.IsNullOrEmpty(input.MonitorType)) extras.Add(new("SetInputAudioMonitorType", new JsonObject { ["inputName"] = input.Name, ["monitorType"] = input.MonitorType }));
        if (extras.Count > 0) await _obs.RequestBatchAsync(extras, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a batch and fails when any part of it failed, so a half-done change is never taken for a whole one.</summary>
    private async Task RequireAllAsync(IReadOnlyList<ObsBatchRequest> requests, CancellationToken cancellationToken)
    {
        var results = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < results.Count; i++)
        {
            if (!results[i].Success) throw new ObsRequestException(requests[i].RequestType, results[i].Code, results[i].Comment);
        }
    }

    /// <summary>Adds what only some engines can read: blend mode, scale filter and the TikTok placement. Missing support just leaves them out.</summary>
    private async Task<ObsItemRecipe> CaptureItemSettingsAsync(ObsItemRecipe recipe, int itemId, CancellationToken cancellationToken)
    {
        var caps = _obs.Capabilities;
        try
        {
            if (caps.Supports("GetSceneItemBlendMode"))
            {
                var blend = await _obs.RequestAsync("GetSceneItemBlendMode", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId }, cancellationToken).ConfigureAwait(false);
                recipe = recipe with { BlendMode = ObsSources.ReadString(blend, "sceneItemBlendMode") };
            }

            if (caps.Supports("GetSceneItemExtras"))
            {
                var extras = await _obs.RequestAsync("GetSceneItemExtras", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId }, cancellationToken).ConfigureAwait(false);
                recipe = recipe with { ScaleFilter = ObsSources.ReadString(extras, "sceneItemScaleFilter") };
                if (extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty("sceneItemTikTok", out var tikTok) && tikTok.ValueKind == JsonValueKind.Object)
                {
                    recipe = recipe with { TikTok = tikTok.Clone() };
                }
            }
        }
        catch (ObsRequestException ex)
        {
            _logger.LogInformation("Couldn't read everything about a scene item: {Message}", ex.Message);
        }

        return recipe;
    }

    private async Task ApplyItemSettingsAsync(ObsItemRecipe recipe, int itemId, CancellationToken cancellationToken)
    {
        var caps = _obs.Capabilities;
        try
        {
            if (recipe.BlendMode is { } blend && caps.Supports("SetSceneItemBlendMode"))
            {
                await _obs.RequestAsync("SetSceneItemBlendMode", new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId, ["sceneItemBlendMode"] = blend }, cancellationToken).ConfigureAwait(false);
            }

            if ((recipe.ScaleFilter is not null || recipe.TikTok is not null) && caps.HasEngineSceneItemExtras)
            {
                var extras = new JsonObject { ["sceneName"] = recipe.SceneName, ["sceneItemId"] = itemId };
                if (recipe.ScaleFilter is { } scale) extras["sceneItemScaleFilter"] = scale;
                if (recipe.TikTok is { } tikTok) extras["sceneItemTikTok"] = JsonNode.Parse(tikTok.GetRawText());
                await _obs.RequestAsync("SetSceneItemExtras", extras, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ObsRequestException ex)
        {
            _logger.LogInformation("Couldn't put back everything about a scene item: {Message}", ex.Message);
        }
    }

    private static JsonNode? ToNode(JsonElement element) =>
        element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? new JsonObject() : JsonNode.Parse(element.GetRawText());

    private static HashSet<string> AllNames(ObsStudioState state)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scene in state.Scenes) names.Add(scene.Name);
        foreach (var input in state.Inputs) names.Add(input.Name);
        return names;
    }

    /// <summary>The trimmed name, or a friendly <see cref="InvalidOperationException"/> when it can't be used.</summary>
    private string ValidateNewName(string? name, string? currentName = null)
    {
        var problem = ObsSources.NameProblem(name, AllNames(State), currentName);
        if (problem is not null) throw new InvalidOperationException(problem);
        return name!.Trim();
    }
}
