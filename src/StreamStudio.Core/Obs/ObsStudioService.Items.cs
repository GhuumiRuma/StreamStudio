using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    public async Task SetItemEnabledAsync(string sceneName, int itemId, bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemEnabled"] = enabled }, cancellationToken).ConfigureAwait(false);
        Announce(s => ReplaceItem(s, sceneName, itemId, i => i with { Enabled = enabled }));
    }

    public async Task SetItemLockedAsync(string sceneName, int itemId, bool locked, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemLocked"] = locked }, cancellationToken).ConfigureAwait(false);
        Announce(s => ReplaceItem(s, sceneName, itemId, i => i with { Locked = locked }));
    }

    public Task MoveItemAsync(string sceneName, int itemId, int steps, CancellationToken cancellationToken = default)
    {
        var scene = State.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        var item = scene.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new ObsGoneException("That source isn't in this scene any more.");
        return SetItemIndexAsync(sceneName, itemId, item.Index + steps, cancellationToken);
    }

    public async Task SetItemIndexAsync(string sceneName, int itemId, int index, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var scene = State.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        var item = scene.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new ObsGoneException("That source isn't in this scene any more.");
        var target = Math.Clamp(index, 0, Math.Max(0, scene.Items.Count - 1));
        if (target == item.Index) return;
        await _obs.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemIndex"] = target }, cancellationToken).ConfigureAwait(false);
        Announce(s => Reorder(s, sceneName, itemId, target));
        ScheduleRefresh();
    }

    internal static ObsStudioState Reorder(ObsStudioState state, string sceneName, int itemId, int target)
    {
        var scene = state.FindScene(sceneName);
        var item = scene?.Items.FirstOrDefault(i => i.Id == itemId);
        if (scene is null || item is null) return state;
        var bottomFirst = scene.Items.OrderBy(i => i.Index).Where(i => i.Id != itemId).ToList();
        bottomFirst.Insert(Math.Clamp(target, 0, bottomFirst.Count), item);
        var items = bottomFirst.Select((x, position) => x with { Index = position }).OrderByDescending(x => x.Index).ToArray();
        return state with { Scenes = state.Scenes.Select(s => ReferenceEquals(s, scene) ? scene with { Items = items } : s).ToArray() };
    }

    /// <summary>
    /// Puts the listed items (bottom first) in this order, in the places they take up between them; the others stay
    /// where they are. Doing it again changes nothing.
    /// </summary>
    internal static ObsStudioState PutInOrder(ObsStudioState state, string sceneName, IReadOnlyList<int> bottomFirst)
    {
        var scene = state.FindScene(sceneName);
        if (scene is null) return state;
        var current = scene.Items.OrderBy(i => i.Index).ToList();
        var byId = new Dictionary<int, ObsSceneItem>(current.Count);
        foreach (var item in current) byId.TryAdd(item.Id, item);
        var listed = bottomFirst.Where(byId.ContainsKey).Distinct().ToList();
        var places = listed.ToHashSet();
        var next = 0;
        var items = current
            .Select(i => places.Contains(i.Id) ? byId[listed[next++]] : i)
            .Select((x, position) => x with { Index = position })
            .OrderByDescending(x => x.Index)
            .ToArray();
        if (items.SequenceEqual(scene.Items)) return state;
        return state with { Scenes = state.Scenes.Select(s => ReferenceEquals(s, scene) ? scene with { Items = items } : s).ToArray() };
    }

    public async Task RenameSourceAsync(string sourceName, string newName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var state = State;
        if (string.Equals(sourceName, state.OverlaySourceName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Stream Studio finds its overlay by this name, so it can't be renamed.");
        }

        var name = ValidateNewName(newName, sourceName);
        if (string.Equals(name, sourceName, StringComparison.Ordinal)) return;
        if (state.FindScene(sourceName) is not null)
        {
            await RenameSceneAsync(sourceName, name, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _obs.RequestAsync("SetInputName", new JsonObject { ["inputName"] = sourceName, ["newInputName"] = name }, cancellationToken).ConfigureAwait(false);
        lock (_gate) _checkedCameras.Remove(sourceName);
        Announce(s => s with
        {
            Scenes = s.Scenes.Select(sc => sc with { Items = sc.Items.Select(i => i.SourceName == sourceName ? i with { SourceName = name } : i).ToArray() }).ToArray(),
            Inputs = s.Inputs.Select(i => i.Name == sourceName ? i with { Name = name } : i).ToArray(),
            MissingCameras = new HashSet<string>(s.MissingCameras.Select(m => m == sourceName ? name : m), StringComparer.Ordinal),
        });
        ScheduleRefresh();
    }

    public async Task<ObsItemRecipe> RemoveItemAsync(string sceneName, int itemId, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var state = State;
        var item = state.FindScene(sceneName)?.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null)
        {
            // An item put in a moment ago may not have reached this picture yet.
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
            state = State;
            item = state.FindScene(sceneName)?.Items.FirstOrDefault(i => i.Id == itemId);
        }

        if (item is null) throw new ObsGoneException("That source isn't in this scene any more.");
        // Whether OBS deletes the source with its last item is never worked out from this picture, which may be behind:
        // the source is always captured first, and kept only when OBS says it is gone afterwards.
        ObsInputRecipe? captured = item.IsGroup ? null : (await CaptureInputsAsync([item.SourceName], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(item.SourceName);
        var recipe = await CaptureItemSettingsAsync(new ObsItemRecipe(sceneName, item.SourceName, item.Index, item.Enabled, item.Locked, item.Transform, null), itemId, cancellationToken).ConfigureAwait(false);
        await _obs.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId }, cancellationToken).ConfigureAwait(false);
        // Best effort: the item is already gone, so a failed check must not fail the removal.
        var input = captured is not null && await IsGoneAsync(item.SourceName, cancellationToken).ConfigureAwait(false) ? captured : null;
        recipe = recipe with { Input = input, Backup = captured };
        // Announced so a refresh that read before the removal can't bring the item back, and the source OBS deleted
        // with it is gone from here too: an undo straight after must create it again.
        Announce(s =>
        {
            var scene = s.FindScene(sceneName);
            if (scene is null) return s;
            var next = s with { Scenes = s.Scenes.Select(x => ReferenceEquals(x, scene) ? scene with { Items = scene.Items.Where(i => i.Id != itemId).ToArray() } : x).ToArray() };
            return input is null ? next : next with { Inputs = next.Inputs.Where(x => !string.Equals(x.Name, item.SourceName, StringComparison.Ordinal)).ToArray() };
        });
        ScheduleRefresh();
        return recipe;
    }

    private async Task<bool> IsGoneAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return (await GoneInputsAsync([name], cancellationToken).ConfigureAwait(false)).Contains(name);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't ask whether a removed source is gone: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Which of these inputs OBS no longer has (asked of OBS, not worked out from the local picture).</summary>
    private async Task<HashSet<string>> GoneInputsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var gone = new HashSet<string>(StringComparer.Ordinal);
        if (names.Count == 0) return gone;
        var results = await _obs.RequestBatchAsync(names.Select(n => new ObsBatchRequest("GetInputSettings", new JsonObject { ["inputName"] = n })).ToArray(), false, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < names.Count && i < results.Count; i++)
        {
            if (!results[i].Success) gone.Add(names[i]);
        }

        return gone;
    }

    /// <summary>True when removing this scene item makes OBS delete the source itself (it isn't used anywhere else).</summary>
    public static bool WillDeleteInput(ObsStudioState state, string sourceName) =>
        state.FindInput(sourceName) is not null && state.UsageCount(sourceName) <= 1;

    public Task<int> RestoreItemAsync(ObsItemRecipe recipe, CancellationToken cancellationToken = default) =>
        RestoreItemAsync(recipe, new ObsItemRestore(), cancellationToken);

    public async Task<int> RestoreItemAsync(ObsItemRecipe recipe, ObsItemRestore progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(progress);
        RequireConnected();
        var id = await RestoreItemCoreAsync(recipe, setIndex: true, progress, cancellationToken).ConfigureAwait(false);
        // Announced now, so the next step (another undo, a layout step) finds the item before any refresh lands.
        Announce(s =>
        {
            var scene = s.FindScene(recipe.SceneName);
            if (scene is null || scene.Items.Any(i => i.Id == id)) return s;
            var input = s.FindInput(recipe.SourceName);
            if (input is null && recipe.Input is { } own)
            {
                var unversioned = ObsSources.Unversioned(own.Kind);
                input = new ObsInputInfo(own.Name, own.Kind, unversioned, ObsSources.KindOf(unversioned, own.Name, s.OverlaySourceName));
                s = s with { Inputs = s.Inputs.Append(input).ToArray() };
            }

            var added = new ObsSceneItem(id, recipe.SourceName, input?.Kind, input?.SourceKind ?? ObsSourceKind.Other, Math.Max(0, recipe.Index), recipe.Enabled, recipe.Locked, false, recipe.Transform);
            var shifted = scene.Items.Select(i => i.Index >= added.Index ? i with { Index = i.Index + 1 } : i).Append(added).OrderByDescending(i => i.Index).ToArray();
            return s with { Scenes = s.Scenes.Select(x => x.Name == scene.Name ? scene with { Items = shifted } : x).ToArray() };
        });
        ScheduleRefresh();
        return id;
    }

    public async Task<int> AddExistingSourceAsync(string sceneName, string sourceName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        if (string.Equals(sourceName, State.OverlaySourceName, StringComparison.Ordinal))
        {
            var overlayItem = await AddOverlayItemAsync(sceneName, true, cancellationToken).ConfigureAwait(false);
            await CatchUpAsync(cancellationToken).ConfigureAwait(false);
            return overlayItem;
        }

        // A shared source goes where it is in another scene (a camera stays in its corner), just under the overlay. It's
        // created hidden and shown once it's there, so viewers never see it jump.
        var state = State;
        var audioOnly = state.FindInput(sourceName) is { } input && ObsSources.IsAudioOnly(input.SourceKind);
        var model = audioOnly
            ? null
            : state.Scenes.Where(s => !string.Equals(s.Name, sceneName, StringComparison.Ordinal))
                .SelectMany(s => s.Items.Where(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal)).Select(i => (Scene: s.Name, Item: i)))
                .Select(p => ((string Scene, ObsSceneItem Item)?)p)
                .FirstOrDefault();
        var created = await _obs.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = sceneName, ["sourceName"] = sourceName, ["sceneItemEnabled"] = audioOnly }, cancellationToken).ConfigureAwait(false);
        var itemId = JsonRead.RoundedInt(created, "sceneItemId") ?? 0;
        if (!audioOnly && itemId > 0)
        {
            if (model is { } from)
            {
                try
                {
                    var placed = await GetItemTransformAsync(from.Scene, from.Item.Id, cancellationToken).ConfigureAwait(false);
                    await _obs.RequestAsync("SetSceneItemTransform", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemTransform"] = placed.ToRequestJson() }, cancellationToken).ConfigureAwait(false);
                }
                catch (ObsRequestException ex)
                {
                    _logger.LogInformation("Couldn't copy where the source is in another scene: {Message}", ex.Message);
                }
            }

            await MoveUnderOverlayAsync(sceneName, itemId, cancellationToken).ConfigureAwait(false);
            await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);
        }

        await CatchUpAsync(cancellationToken).ConfigureAwait(false);
        return itemId;
    }

    public async Task SetTransformAsync(string sceneName, int itemId, ObsTransform transform, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transform);
        RequireConnected();
        await _obs.RequestAsync("SetSceneItemTransform", new JsonObject
        {
            ["sceneName"] = sceneName,
            ["sceneItemId"] = itemId,
            ["sceneItemTransform"] = transform.ToRequestJson(),
        }, cancellationToken).ConfigureAwait(false);
        Confirm(s => ReplaceItem(s, sceneName, itemId, i => i with { Transform = transform }));
    }

    public async Task SetTransformsAsync(string sceneName, IReadOnlyList<ObsItemTransform> transforms, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transforms);
        RequireConnected();
        var scene = State.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        var present = scene.Items.Select(i => i.Id).ToHashSet();
        var wanted = transforms
            .Where(t => t?.Transform is not null && present.Contains(t.Id))
            .GroupBy(t => t.Id)
            .Select(g => g.Last())
            .ToArray();
        if (wanted.Length == 0)
        {
            return;
        }

        if (wanted.Length == 1)
        {
            await SetTransformAsync(sceneName, wanted[0].Id, wanted[0].Transform, cancellationToken).ConfigureAwait(false);
            return;
        }

        var requests = wanted.Select(t => new ObsBatchRequest("SetSceneItemTransform", new JsonObject
        {
            ["sceneName"] = sceneName,
            ["sceneItemId"] = t.Id,
            ["sceneItemTransform"] = t.Transform.ToRequestJson(),
        })).ToArray();
        var results = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
        var done = new List<ObsItemTransform>(wanted.Length);
        ObsBatchResult? failure = null;
        for (var i = 0; i < wanted.Length; i++)
        {
            if (i < results.Count && results[i].Success)
            {
                done.Add(wanted[i]);
            }
            else
            {
                failure ??= i < results.Count ? results[i] : new ObsBatchResult("SetSceneItemTransform", false, 0, "No answer.", default);
            }
        }

        if (done.Count > 0)
        {
            Confirm(s => done.Aggregate(s, (current, t) => ReplaceItem(current, sceneName, t.Id, i => i with { Transform = t.Transform })));
        }

        if (failure is not null)
        {
            throw new ObsRequestException(failure.RequestType, failure.Code, failure.Comment);
        }
    }

    public async Task SetItemOrderAsync(string sceneName, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bottomFirst);
        RequireConnected();
        var scene = State.FindScene(sceneName) ?? throw new ObsGoneException("That scene isn't in OBS any more.");
        var current = scene.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();
        var moves = ObsArrange.IndexMoves(current, bottomFirst);
        if (moves.Count == 0)
        {
            return;
        }

        // Each move builds on the one before, so the first failure stops the rest (they'd land in the wrong places).
        var requests = moves.Select(m => new ObsBatchRequest("SetSceneItemIndex", new JsonObject
        {
            ["sceneName"] = sceneName,
            ["sceneItemId"] = m.Id,
            ["sceneItemIndex"] = m.Index,
        })).ToArray();
        var results = await _obs.RequestBatchAsync(requests, true, cancellationToken).ConfigureAwait(false);
        var done = new List<(int Id, int Index)>(moves.Count);
        ObsBatchResult? failure = null;
        for (var i = 0; i < moves.Count; i++)
        {
            if (i < results.Count && results[i].Success)
            {
                done.Add(moves[i]);
                continue;
            }

            failure = i < results.Count ? results[i] : new ObsBatchResult("SetSceneItemIndex", false, 0, "No answer.", default);
            break;
        }

        if (done.Count > 0)
        {
            var order = current.ToList();
            foreach (var (id, index) in done)
            {
                order.Remove(id);
                order.Insert(Math.Clamp(index, 0, order.Count), id);
            }

            // Confirmed as the order it ended in, not as the moves: a refresh that was already reading may have read
            // either order, and the same moves again on top of the new one can shuffle it.
            Confirm(s => PutInOrder(s, sceneName, order));
        }

        await CatchUpAsync(cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            throw new ObsRequestException(failure.RequestType, failure.Code, failure.Comment);
        }
    }

    public async Task<ObsTransform> ApplyLayoutAsync(string sceneName, int itemId, ObsLayoutPreset preset, CancellationToken cancellationToken = default)
    {
        var state = State;
        var item = state.FindScene(sceneName)?.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new ObsGoneException("That source isn't in this scene any more.");
        var (width, height) = CanvasSize(state);
        var next = ObsLayoutMath.ApplyPreset(item.Transform, preset, width, height);
        await SetTransformAsync(sceneName, itemId, next, cancellationToken).ConfigureAwait(false);
        return item.Transform;
    }

    private static (double Width, double Height) CanvasSize(ObsStudioState state) =>
        state.Video is { BaseWidth: > 0, BaseHeight: > 0 } video ? (video.BaseWidth, video.BaseHeight) : (1920, 1080);

    public async Task<IReadOnlyList<ObsListItem>> GetListItemsAsync(string inputName, string propertyName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.RequestAsync("GetInputPropertiesListPropertyItems", new JsonObject { ["inputName"] = inputName, ["propertyName"] = propertyName }, cancellationToken).ConfigureAwait(false);
        return ParseListItems(response);
    }

    internal static IReadOnlyList<ObsListItem> ParseListItems(JsonElement response)
    {
        var result = new List<ObsListItem>();
        if (!response.TryGetProperty("propertyItems", out var items) || items.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in items.EnumerateArray())
        {
            var value = item.TryGetProperty("itemValue", out var v) ? ObsSources.ListValue(v) : string.Empty;
            var name = JsonRead.Text(item, "itemName");
            result.Add(new ObsListItem(string.IsNullOrWhiteSpace(name) ? value : name, value, JsonRead.Bool(item, "itemEnabled") ?? true));
        }

        return result;
    }

    public async Task<JsonElement> GetInputSettingsAsync(string inputName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var current = await _obs.RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = inputName }, cancellationToken).ConfigureAwait(false);
        var settings = current.TryGetProperty("inputSettings", out var s) ? s : default;
        var kind = JsonRead.Text(current, "inputKind") ?? State.FindInput(inputName)?.Kind;
        if (string.IsNullOrEmpty(kind)) return settings.ValueKind == JsonValueKind.Object ? settings.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
        try
        {
            var defaults = await _obs.RequestAsync("GetInputDefaultSettings", new JsonObject { ["inputKind"] = kind }, cancellationToken).ConfigureAwait(false);
            return ObsSources.MergeDefaults(defaults.TryGetProperty("defaultInputSettings", out var d) ? d : default, settings);
        }
        catch (ObsRequestException)
        {
            return ObsSources.MergeDefaults(default, settings);
        }
    }

    public async Task SetInputSettingsAsync(string inputName, JsonObject settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RequireConnected();
        await _obs.RequestAsync("SetInputSettings", new JsonObject { ["inputName"] = inputName, ["inputSettings"] = settings.DeepClone(), ["overlay"] = true }, cancellationToken).ConfigureAwait(false);
        if (State.FindInput(inputName)?.SourceKind == ObsSourceKind.Camera)
        {
            lock (_gate) _checkedCameras.Remove(inputName);
            _ = CheckCamerasQuietlyAsync(CameraRecheckDelay);
        }
    }


    public async Task TryReopenInputAsync(string inputName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputName);
        RequireConnected();
        await _obs.RequestAsync("SetInputSettings", new JsonObject
        {
            ["inputName"] = inputName,
            ["inputSettings"] = new JsonObject { ["synchronous_activate"] = true },
            ["overlay"] = true,
        }, cancellationToken).ConfigureAwait(false);
        Update(s => s with { SourceIssues = s.SourceIssues.Where(i => !string.Equals(i.SourceName, inputName, StringComparison.Ordinal)).ToArray() });
    }

    public async Task<(IReadOnlyList<ObsListItem> Items, ObsSourceDraft? Draft)> GetDeviceChoicesAsync(ObsNewSourceType type, string sceneName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var sourceKind = ObsSources.KindFor(type);
        var properties = ObsSources.DevicePropertyNames(sourceKind);
        if (properties.Count == 0) return ([], null);
        var unversioned = ObsSources.UnversionedKindFor(type);
        var kind = ObsSources.ResolveKind(unversioned, await GetInputKindsAsync(cancellationToken).ConfigureAwait(false))
            ?? throw new InvalidOperationException("Your OBS can't add this kind of source.");

        // Read the list from a source of the same kind when there is one, so nothing new is opened just to look.
        var existing = State.Inputs.FirstOrDefault(i => string.Equals(i.UnversionedKind, unversioned, StringComparison.Ordinal));
        ObsSourceDraft? draft = null;
        var listFrom = existing?.Name;
        if (listFrom is null)
        {
            var name = ObsSources.UniqueName(ObsSources.DefaultName(type), AllNames(State));
            var initial = ObsSources.DraftSettings(type);

            // Marked before OBS makes it, so the camera check, the lists and the mixer never take it for one of hers.
            lock (_gate) _drafts.Add(name);
            PublishDrafts();
            JsonElement created;
            try
            {
                created = await _obs.RequestAsync("CreateInput", new JsonObject
                {
                    ["sceneName"] = sceneName,
                    ["inputName"] = name,
                    ["inputKind"] = kind,
                    ["inputSettings"] = initial,
                    ["sceneItemEnabled"] = false,
                }, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_gate) _drafts.Remove(name);
                PublishDrafts();
                throw;
            }

            draft = new ObsSourceDraft(type, name, kind, sceneName, JsonRead.RoundedInt(created, "sceneItemId") ?? 0);
            listFrom = name;
            ScheduleRefresh();
        }

        foreach (var property in properties)
        {
            try
            {
                var items = await GetListItemsAsync(listFrom, property, cancellationToken).ConfigureAwait(false);
                return (items, draft);
            }
            catch (ObsRequestException ex) when (ex.Code is ObsRequestException.ResourceNotFound or 602 or 603 or 400)
            {
                // Try the next property name (OBS renamed some of them between versions).
            }
        }

        return ([], draft);
    }

    public async Task<IReadOnlyList<ObsListItem>> ListDeviceChoicesAsync(ObsNewSourceType type, string inputName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputName);
        RequireConnected();
        foreach (var property in ObsSources.DevicePropertyNames(ObsSources.KindFor(type)))
        {
            try
            {
                return await GetListItemsAsync(inputName, property, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException ex) when (ex.Code is ObsRequestException.ResourceNotFound or 602 or 603 or 400)
            {
            }
        }

        return [];
    }

    public async Task CancelDraftAsync(ObsSourceDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        // Only a helper this connection still knows: after a scene collection switch, or once it was added, a source
        // with that name is a real one and stays.
        bool known;
        lock (_gate) known = _drafts.Contains(draft.InputName);
        if (!known) return;
        try
        {
            if (!_obs.IsConnected) return;
            try
            {
                await _obs.RequestAsync("RemoveInput", new JsonObject { ["inputName"] = draft.InputName }, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException ex) when (ex.Code == ObsRequestException.ResourceNotFound)
            {
            }
        }
        finally
        {
            // Not hidden any more even if OBS couldn't remove it: a leftover then shows up (with its "pick your camera"
            // note) so it can be removed by hand.
            lock (_gate) _drafts.Remove(draft.InputName);
            PublishDrafts();
        }

        ScheduleRefresh();
    }

    public async Task<int> AddSourceAsync(string sceneName, ObsNewSource source, ObsSourceDraft? draft = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireConnected();
        if (source.Type == ObsNewSourceType.Overlay)
        {
            if (draft is not null) await CancelDraftAsync(draft, cancellationToken).ConfigureAwait(false);
            var overlayItem = await AddOverlayItemAsync(sceneName, State.OverlayExists, cancellationToken).ConfigureAwait(false);
            await CatchUpAsync(cancellationToken).ConfigureAwait(false);
            return overlayItem;
        }

        var state = State;
        var (canvasWidth, canvasHeight) = CanvasSize(state);
        var settings = ObsSources.InitialSettings(source, (int)canvasWidth, (int)canvasHeight, null);
        string name;
        int itemId;
        string? renameDraftFrom = null;
        if (draft is not null)
        {
            bool known;
            lock (_gate) known = _drafts.Contains(draft.InputName);
            if (!known) throw new InvalidOperationException("OBS switched to another set of scenes while this window was open. Close it and try again.");
            sceneName = draft.SceneName;
            name = ValidateNewName(source.Name, draft.InputName);
            if (settings.Count > 0)
            {
                await _obs.RequestAsync("SetInputSettings", new JsonObject { ["inputName"] = draft.InputName, ["inputSettings"] = settings, ["overlay"] = true }, cancellationToken).ConfigureAwait(false);
            }

            if (!string.Equals(name, draft.InputName, StringComparison.Ordinal)) renameDraftFrom = draft.InputName;
            itemId = draft.SceneItemId;
        }
        else
        {
            name = ValidateNewName(source.Name);
            var kind = ObsSources.ResolveKind(ObsSources.UnversionedKindFor(source.Type), await GetInputKindsAsync(cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Your OBS can't add this kind of source.");
            var created = await _obs.RequestAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = sceneName,
                ["inputName"] = name,
                ["inputKind"] = kind,
                ["inputSettings"] = settings,
                ["sceneItemEnabled"] = false,
            }, cancellationToken).ConfigureAwait(false);
            itemId = JsonRead.RoundedInt(created, "sceneItemId") ?? throw new ObsException("OBS didn't say where it put the source.");
        }

        if (!ObsSources.IsAudioOnly(ObsSources.KindFor(source.Type)))
        {
            try
            {
                await PlaceNewItemAsync(sceneName, itemId, source.Type, source.Placement ?? ObsSources.DefaultPlacement(source.Type), canvasWidth, canvasHeight, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't place the new source: {Message}", ex.Message);
            }

            await MoveUnderOverlayAsync(sceneName, itemId, cancellationToken).ConfigureAwait(false);
        }

        // Shown only once it's in place, so viewers never see it jump.
        await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);

        // A draft keeps its own name until the rest worked, so a failed add can still be cancelled by that name.
        if (renameDraftFrom is not null)
        {
            await _obs.RequestAsync("SetInputName", new JsonObject { ["inputName"] = renameDraftFrom, ["newInputName"] = name }, cancellationToken).ConfigureAwait(false);
        }

        // From here it's hers: listed, heard and checked like any other source, and never removed as a helper.
        if (draft is not null)
        {
            lock (_gate) _drafts.Remove(draft.InputName);
            PublishDrafts();
        }

        if (source.AddToAllScenes)
        {
            var others = State.Scenes.Where(s => !string.Equals(s.Name, sceneName, StringComparison.Ordinal) && !s.Contains(name)).Select(s => s.Name).ToArray();
            if (others.Length > 0)
            {
                await AddToOtherScenesAsync(others, name, sceneName, itemId, ObsSources.IsAudioOnly(ObsSources.KindFor(source.Type)), cancellationToken).ConfigureAwait(false);
            }
        }

        if (source.Type == ObsNewSourceType.Camera)
        {
            lock (_gate) _checkedCameras.Remove(name);
        }

        await CatchUpAsync(cancellationToken).ConfigureAwait(false);
        return itemId;
    }

    /// <summary>
    /// Shares a new source into other scenes at the same spot as in <paramref name="sceneName"/>, just under the overlay.
    /// Visual sources are created hidden, placed, then shown, so viewers never see one appear full size in a corner first.
    /// </summary>
    private async Task AddToOtherScenesAsync(string[] others, string sourceName, string sceneName, int itemId, bool audioOnly, CancellationToken cancellationToken)
    {
        ObsTransform? placed = null;
        if (!audioOnly)
        {
            try
            {
                placed = await GetItemTransformAsync(sceneName, itemId, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't read where the new source was put: {Message}", ex.Message);
            }
        }

        var created = await _obs.RequestBatchAsync(
            others.Select(other => new ObsBatchRequest("CreateSceneItem", new JsonObject { ["sceneName"] = other, ["sourceName"] = sourceName, ["sceneItemEnabled"] = audioOnly })).ToArray(),
            false,
            cancellationToken).ConfigureAwait(false);
        if (audioOnly) return;

        var added = new List<(string Scene, int ItemId)>();
        for (var i = 0; i < others.Length && i < created.Count; i++)
        {
            if (created[i].Success && JsonRead.RoundedInt(created[i].ResponseData, "sceneItemId") is { } otherId) added.Add((others[i], otherId));
        }

        var follow = new List<ObsBatchRequest>();
        if (placed is not null)
        {
            follow.AddRange(added.Select(a => new ObsBatchRequest("SetSceneItemTransform", new JsonObject { ["sceneName"] = a.Scene, ["sceneItemId"] = a.ItemId, ["sceneItemTransform"] = placed.ToRequestJson() })));
        }

        follow.AddRange(await UnderOverlayMovesAsync(added, cancellationToken).ConfigureAwait(false));
        follow.AddRange(added.Select(a => new ObsBatchRequest("SetSceneItemEnabled", new JsonObject { ["sceneName"] = a.Scene, ["sceneItemId"] = a.ItemId, ["sceneItemEnabled"] = true })));
        if (follow.Count > 0) await _obs.RequestBatchAsync(follow, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts a new item just under the Stream Studio overlay, so stickers, goals and text stay in front of it.</summary>
    private async Task MoveUnderOverlayAsync(string sceneName, int itemId, CancellationToken cancellationToken)
    {
        var moves = await UnderOverlayMovesAsync([(sceneName, itemId)], cancellationToken).ConfigureAwait(false);
        if (moves.Count > 0) await _obs.RequestBatchAsync(moves, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The moves that put each new item just under the Stream Studio overlay in its scene, so stickers, goals and text
    /// stay in front of a new camera, window or picture. Items already under it, and scenes without it, are left alone.
    /// </summary>
    private async Task<List<ObsBatchRequest>> UnderOverlayMovesAsync(IReadOnlyList<(string Scene, int ItemId)> added, CancellationToken cancellationToken)
    {
        var moves = new List<ObsBatchRequest>();
        var state = State;
        var overlayName = state.OverlaySourceName;
        var withOverlay = added.Where(a => a.ItemId > 0 && state.FindScene(a.Scene)?.Contains(overlayName) == true).ToArray();
        if (withOverlay.Length == 0) return moves;

        // Read fresh: the new items aren't in the state yet, and OBS's order is what counts.
        var lists = await _obs.RequestBatchAsync(
            withOverlay.Select(a => new ObsBatchRequest("GetSceneItemList", new JsonObject { ["sceneName"] = a.Scene })).ToArray(),
            false,
            cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < withOverlay.Length && i < lists.Count; i++)
        {
            if (!lists[i].Success) continue;
            var items = ParseItems(lists[i].ResponseData, overlayName);
            var overlay = items.FirstOrDefault(x => string.Equals(x.SourceName, overlayName, StringComparison.Ordinal));
            var item = items.FirstOrDefault(x => x.Id == withOverlay[i].ItemId);
            if (overlay is null || item is null || item.Index < overlay.Index) continue;
            moves.Add(new ObsBatchRequest("SetSceneItemIndex", new JsonObject { ["sceneName"] = withOverlay[i].Scene, ["sceneItemId"] = item.Id, ["sceneItemIndex"] = overlay.Index }));
        }

        return moves;
    }

    private async Task PlaceNewItemAsync(string sceneName, int itemId, ObsNewSourceType type, ObsLayoutPreset? preset, double canvasWidth, double canvasHeight, CancellationToken cancellationToken)
    {
        if (preset is null) return;
        var current = await GetItemTransformAsync(sceneName, itemId, cancellationToken).ConfigureAwait(false);
        if (preset == ObsLayoutPreset.Center && type is ObsNewSourceType.Picture or ObsNewSourceType.Text)
        {
            // Pictures and text get their size a moment after they're created; wait briefly so they can be centred (and shrunk if huge).
            for (var attempt = 0; attempt < 8 && (current.SourceWidth <= 0 || current.SourceHeight <= 0); attempt++)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                current = await GetItemTransformAsync(sceneName, itemId, cancellationToken).ConfigureAwait(false);
            }

            var placed = ObsLayoutMath.CenterAndShrink(current, canvasWidth, canvasHeight, 0.8);
            await SetTransformAsync(sceneName, itemId, placed, cancellationToken).ConfigureAwait(false);
            return;
        }

        await SetTransformAsync(sceneName, itemId, ObsLayoutMath.ApplyPreset(current, preset.Value, canvasWidth, canvasHeight), cancellationToken).ConfigureAwait(false);
    }

    private async Task<ObsTransform> GetItemTransformAsync(string sceneName, int itemId, CancellationToken cancellationToken)
    {
        var response = await _obs.RequestAsync("GetSceneItemTransform", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId }, cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("sceneItemTransform", out var t) && t.ValueKind == JsonValueKind.Object ? ObsTransform.FromJson(t) : ObsTransform.Identity;
    }

    public async Task<ObsOverlayAddResult> AddOverlayToScenesAsync(IReadOnlyCollection<string>? sceneNames = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var state = State;
        var targets = (sceneNames ?? state.ScenesMissingOverlay).Where(n => state.FindScene(n) is { } s && !s.Contains(state.OverlaySourceName)).ToArray();
        var exists = state.OverlayExists;
        var added = 0;
        var failed = new List<string>();
        var placed = new List<(string SceneName, int ItemId)>();
        foreach (var scene in targets)
        {
            try
            {
                placed.Add((scene, await AddOverlayItemAsync(scene, exists, cancellationToken).ConfigureAwait(false)));
                exists = true;
                added++;
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't add the overlay to a scene: {Message}", ex.Message);
                failed.Add(scene);
            }
        }

        await CatchUpAsync(cancellationToken).ConfigureAwait(false);
        return new ObsOverlayAddResult(added, failed) { Items = placed };
    }

    /// <summary>Adds the overlay on top of a scene and locks it (creating the Browser Source the first time).</summary>
    private async Task<int> AddOverlayItemAsync(string sceneName, bool overlayExists, CancellationToken cancellationToken)
    {
        var name = OverlayName;
        int itemId;
        if (overlayExists)
        {
            var created = await _obs.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = sceneName, ["sourceName"] = name, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);
            itemId = JsonRead.RoundedInt(created, "sceneItemId") ?? 0;
        }
        else
        {
            var (width, height) = CanvasSize(State);
            var settings = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Overlay, name), (int)width, (int)height, _overlay.OverlayUrl);
            var created = await _obs.RequestAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = sceneName,
                ["inputName"] = name,
                ["inputKind"] = "browser_source",
                ["inputSettings"] = settings,
                ["sceneItemEnabled"] = true,
            }, cancellationToken).ConfigureAwait(false);
            itemId = JsonRead.RoundedInt(created, "sceneItemId") ?? 0;
            try
            {
                // Like "Set up OBS for me": so she hears the soundboard in her headphones too.
                await _obs.RequestAsync("SetInputAudioMonitorType", new JsonObject { ["inputName"] = name, ["monitorType"] = "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT" }, cancellationToken).ConfigureAwait(false);
            }
            catch (ObsRequestException)
            {
            }
        }

        if (itemId > 0)
        {
            await _obs.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = sceneName, ["sceneItemId"] = itemId, ["sceneItemLocked"] = true }, cancellationToken).ConfigureAwait(false);
        }

        return itemId;
    }

    public async Task<bool> OpenSourcePropertiesAsync(string inputName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        if (!_obs.Capabilities.Supports("OpenInputPropertiesDialog")) return false;
        await _obs.RequestAsync("OpenInputPropertiesDialog", new JsonObject { ["inputName"] = inputName }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task CheckCamerasAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!_obs.IsConnected) return;
        if (force) await RefreshAsync(cancellationToken).ConfigureAwait(false);
        var state = State;
        var cameras = state.Inputs.Where(i => i.UnversionedKind == "dshow_input").Select(i => i.Name).ToArray();
        string[] toCheck;
        lock (_gate)
        {
            // Cameras marked missing are checked again every time: OBS before 30.1 doesn't say when a source's settings
            // change, so a camera fixed in OBS itself would otherwise stay marked until Stream Studio reconnects.
            // The wizard's hidden helper has no camera on purpose, so it's never checked.
            toCheck = cameras
                .Where(c => !_drafts.Contains(c) && !_camerasBeingChecked.Contains(c) && (force || !_checkedCameras.Contains(c) || state.MissingCameras.Contains(c)))
                .ToArray();
            foreach (var camera in toCheck)
            {
                _checkedCameras.Add(camera);
                _camerasBeingChecked.Add(camera);
            }
        }

        if (toCheck.Length == 0) return;
        var generation = Volatile.Read(ref _generation);
        (HashSet<string> Found, HashSet<string> Missing)? result;
        bool changedMeanwhile;
        try
        {
            result = await CheckCamerasCoreAsync(toCheck, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                foreach (var camera in toCheck) _camerasBeingChecked.Remove(camera);
                changedMeanwhile = toCheck.Count(_camerasChangedWhileChecking.Remove) > 0;
            }
        }

        bool current;
        lock (_gate) current = generation == _generation;
        if (current && result is { } checkedCameras)
        {
            var (found, missing) = checkedCameras;
            Update(s =>
            {
                var next = new HashSet<string>(s.MissingCameras.Where(m => !found.Contains(m)), StringComparer.Ordinal);
                next.UnionWith(missing);
                return next.SetEquals(s.MissingCameras) ? s : s with { MissingCameras = next };
            });
        }

        // OBS said a camera's settings changed while this check was asking about it, so that answer may be old.
        if (current && changedMeanwhile) _ = CheckCamerasQuietlyAsync(TimeSpan.Zero);
    }

    private async Task<(HashSet<string> Found, HashSet<string> Missing)?> CheckCamerasCoreAsync(string[] toCheck, CancellationToken cancellationToken)
    {
        var requests = new List<ObsBatchRequest>(toCheck.Length * 2);
        foreach (var camera in toCheck)
        {
            requests.Add(new("GetInputSettings", new JsonObject { ["inputName"] = camera }));
            requests.Add(new("GetInputPropertiesListPropertyItems", new JsonObject { ["inputName"] = camera, ["propertyName"] = "video_device_id" }));
        }

        IReadOnlyList<ObsBatchResult> results;
        try
        {
            results = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or TimeoutException or ObsRequestException)
        {
            lock (_gate) foreach (var camera in toCheck) _checkedCameras.Remove(camera);
            return null;
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        var missing = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < toCheck.Length; i++)
        {
            if (i * 2 + 1 >= results.Count) break;
            var settings = results[i * 2];
            var list = results[i * 2 + 1];
            if (!settings.Success || !list.Success) continue;
            var device = settings.ResponseData.TryGetProperty("inputSettings", out var s) ? JsonRead.Text(s, "video_device_id") : null;
            if (ObsSources.IsCameraMissing(device, ParseListItems(list.ResponseData))) missing.Add(toCheck[i]);
            else found.Add(toCheck[i]);
        }

        return (found, missing);
    }
}
