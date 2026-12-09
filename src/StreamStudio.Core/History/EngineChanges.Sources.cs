using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

// Items and sources: showing and hiding, locking, removing, adding, renaming, and the bigger one-click changes.
public sealed partial class EngineChanges
{
    /// <summary>Shows or hides something in a scene.</summary>
    public Task SetItemEnabledAsync(string scene, int itemId, bool enabled, CancellationToken cancellationToken = default) =>
        SwitchAsync(scene, itemId, enabled, enabled ? HistoryWords.ShowedItem : HistoryWords.HidItem, _studio.SetItemEnabledAsync, cancellationToken);

    /// <summary>Locks or unlocks something in a scene.</summary>
    public Task SetItemLockedAsync(string scene, int itemId, bool locked, CancellationToken cancellationToken = default) =>
        SwitchAsync(scene, itemId, locked, locked ? HistoryWords.LockedItem : HistoryWords.UnlockedItem, _studio.SetItemLockedAsync, cancellationToken);

    /// <summary>Takes something out of a scene. Undo puts it back where it was, as it was.</summary>
    public Task RemoveItemAsync(string scene, int itemId, CancellationToken cancellationToken = default)
    {
        var item = ItemAt(scene, itemId);
        var description = Described(scene, HistoryWords.RemovedItem(SourceNameOf(scene, itemId) ?? "it"));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var held = new ItemHold();
            await TakeOutAsync(item, held, ct).ConfigureAwait(false);
            _history.Record(Entry(description,
                undo: c => PutBackAsync(item, held, c),
                redo: c => TakeOutAsync(item, held, c),
                SourcesArea));
            return true;
        }, cancellationToken);
    }

    /// <summary>Puts a source that is already in another scene into this one. Returns the new item's id.</summary>
    public Task<int> AddExistingSourceAsync(string scene, string sourceName, CancellationToken cancellationToken = default, bool enabled = true)
    {
        var description = Described(scene, HistoryWords.AddedSource(sourceName));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var id = await _studio.AddExistingSourceAsync(scene, sourceName, ct, enabled).ConfigureAwait(false);
            if (id > 0) RecordAddedItems(description, [_map.Item(_map.Scene(scene), id, _map.Source(sourceName))], everywhere: false);
            return id;
        }, cancellationToken);
    }

    /// <summary>
    /// Makes a new source and puts it in the scene (and every other scene when it was asked to). Undo takes it out of every
    /// scene it was put in; the engine then deletes it, and redo makes it again. Returns the new item's id in <paramref name="scene"/>.
    /// </summary>
    public Task<int> AddSourceAsync(string scene, ObsNewSource source, ObsSourceDraft? draft = null, CancellationToken cancellationToken = default)
    {
        var overlay = source.Type == ObsNewSourceType.Overlay;
        var description = overlay
            ? HistoryWords.AddedOverlay([scene])
            : Described(scene, HistoryWords.AddedSource(source.Name));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var id = await _studio.AddSourceAsync(scene, source, draft, ct).ConfigureAwait(false);
            if (id <= 0) return id;
            var name = _studio.State.FindScene(scene)?.Items.FirstOrDefault(i => i.Id == id)?.SourceName ?? source.Name;
            var src = overlay ? _map.Source(name) : _map.NewSource(name);
            RecordAddedItems(description, [_map.Item(_map.Scene(scene), id, src)], everywhere: !overlay);
            return id;
        }, cancellationToken);
    }

    /// <summary>Renames a source (in every scene that shows it).</summary>
    public Task RenameSourceAsync(string sourceName, string newName, CancellationToken cancellationToken = default)
    {
        var description = HistoryWords.RenamedSource(sourceName, newName);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var source = _map.Source(sourceName);
            await _studio.RenameSourceAsync(sourceName, newName, ct).ConfigureAwait(false);
            _map.RenameSource(source, newName);
            _history.Record(Entry(description,
                undo: c => RenameSourceToAsync(source, sourceName, c),
                redo: c => RenameSourceToAsync(source, newName, c),
                SourcesArea));
            return true;
        }, cancellationToken);
    }

    /// <summary>Puts the overlay on top of scenes that lack it. Undo takes off only what this added; redo puts it back on.</summary>
    public Task<ObsOverlayAddResult> AddOverlayAsync(IReadOnlyCollection<string> scenes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        return _history.RunActionAsync(SourcesArea, HistoryWords.AddedOverlay(scenes.ToArray()), async ct =>
        {
            var result = await _studio.AddOverlayToScenesAsync(scenes, ct).ConfigureAwait(false);
            if (result.Added > 0 && result.Items.Count > 0)
            {
                var overlay = _map.Source(_studio.State.OverlaySourceName);
                var items = result.Items.Select(i => _map.Item(_map.Scene(i.SceneName), i.ItemId, overlay)).ToArray();
                RecordAddedItems(HistoryWords.AddedOverlay(result.Items.Select(i => i.SceneName).Distinct().ToArray()), items, everywhere: false);
            }

            return result;
        }, cancellationToken);
    }

    /// <summary>Shows a game another way (its window or the whole screen) where the game itself can't be captured.</summary>
    public Task<ObsGameFallback> ShowGameAnotherWayAsync(string game, ObsNewSourceType instead, string description, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var fallback = await _studio.ShowGameAnotherWayAsync(game, instead, ct).ConfigureAwait(false);
            var gameSource = _map.Source(fallback.GameSourceName);
            var newSource = _map.NewSource(fallback.NewSourceName);
            var places = fallback.Places.Select(p =>
            {
                var scene = _map.Scene(p.SceneName);
                return new GamePlace(_map.Item(scene, p.GameItemId, gameSource), _map.Item(scene, p.NewItemId, newSource), p.GameWasEnabled);
            }).ToList();
            _history.Record(Entry(description,
                undo: c => PutGameBackAsync(gameSource, newSource, instead, places, c),
                redo: c => ShowGameAgainAsync(gameSource, newSource, instead, places, c),
                SourcesArea));
            return fallback;
        }, cancellationToken);

    /// <summary>Makes sources that use the same camera into one shared source. Undo unshares them.</summary>
    public Task<ObsDeviceShare> ShareDeviceAsync(ObsDuplicateDevice device, string keepName, string description, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var share = await _studio.ShareDeviceAsync(device, keepName, ct).ConfigureAwait(false);
            var keep = _map.Source(share.KeepName);
            var folded = device.AllNames.Where(n => !string.Equals(n, share.KeepName, StringComparison.Ordinal)).Select(_map.Source).ToArray();
            var copies = new List<ShareCopy>();
            for (var i = 0; i < share.Removed.Count; i++)
            {
                var recipe = share.Removed[i];
                var id = i < share.OldIds.Length ? share.OldIds[i] : 0;
                var source = _map.Source(recipe.SourceName);
                var copy = id > 0 ? _map.Item(_map.Scene(recipe.SceneName), id, source) : null;
                if (copy is not null) _map.ItemRemoved(copy);
                copies.Add(new ShareCopy(recipe, copy, source));
                if (recipe.Input is not null) _map.SourceRemoved(source);
            }

            var added = share.Added.Select(a => _map.Item(_map.Scene(a.SceneName), a.ItemId, keep)).ToList();
            var state = new ShareState(keep, folded, copies, added, device);
            _history.Record(Entry(description,
                undo: c => UnshareAsync(state, c),
                redo: c => ShareAgainAsync(state, c),
                SourcesArea));
            return share;
        }, cancellationToken);

    private ItemRef ItemAt(string scene, int itemId) =>
        _map.Item(_map.Scene(scene), itemId, _map.Source(SourceNameOf(scene, itemId) ?? "it"));

    private async Task SwitchAsync(string scene, int itemId, bool value, Func<string, string> words, Func<string, int, bool, CancellationToken, Task> apply, CancellationToken cancellationToken)
    {
        var sourceName = SourceNameOf(scene, itemId);
        var description = Described(scene, words(sourceName ?? "it"));
        await _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var item = sourceName is null ? null : ItemAt(scene, itemId);
            await apply(scene, itemId, value, ct).ConfigureAwait(false);
            if (item is null) return true;
            _history.Record(Entry(description,
                undo: async c =>
                {
                    var (at, id) = await ResolveAsync(item, c).ConfigureAwait(false);
                    await apply(at, id, !value, c).ConfigureAwait(false);
                },
                redo: async c =>
                {
                    var (at, id) = await ResolveAsync(item, c).ConfigureAwait(false);
                    await apply(at, id, value, c).ConfigureAwait(false);
                },
                SourcesArea));
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What was taken out of the engine when something was removed: the recipe to put it back.</summary>
    private sealed class ItemHold
    {
        public ObsItemRecipe? Recipe { get; set; }

        /// <summary>How far putting it back has got, so a retry finishes the same item.</summary>
        public ObsItemRestore Progress { get; set; } = new();
    }

    private sealed record Removal(ItemRef Item, ItemHold Hold);

    private sealed record GamePlace(ItemRef Game, ItemRef Instead, bool GameWasEnabled);

    private sealed record ShareCopy(ObsItemRecipe Recipe, ItemRef? Item, SourceRef Source);

    private sealed record ShareState(SourceRef Keep, SourceRef[] Folded, List<ShareCopy> Copies, List<ItemRef> Added, ObsDuplicateDevice Device)
    {
        /// <summary>The unshare in progress, kept across tries so copies already put back aren't put back twice.</summary>
        public ObsDeviceShare? Pending { get; set; }
    }

    /// <summary>
    /// Finds where an item is now. Before anything acts on an item the engine must still show the source this change expects at
    /// that number; if it doesn't, the change is gone and never acts on whatever took its place.
    /// </summary>
    private async Task<(string Scene, int Id)> ResolveAsync(ItemRef item, CancellationToken cancellationToken)
    {
        if (item.Gone || item.Id == 0 || item.Scene.Removed || item.Source.Removed) throw new HistoryCannotApplyException(Gone);
        if (!Shows(item))
        {
            await _studio.RefreshAsync(cancellationToken).ConfigureAwait(false);
            if (!Shows(item))
            {
                item.Gone = true;
                throw new HistoryCannotApplyException(Gone);
            }
        }

        return (item.Scene.Name, item.Id);
    }

    private bool Shows(ItemRef item) =>
        !item.Gone && item.Id > 0 && !item.Scene.Removed &&
        _studio.State.FindScene(item.Scene.Name)?.Items.Any(i => i.Id == item.Id && string.Equals(i.SourceName, item.Source.Name, StringComparison.Ordinal)) == true;

    private async Task TakeOutAsync(ItemRef item, ItemHold hold, CancellationToken cancellationToken)
    {
        var (scene, id) = await ResolveAsync(item, cancellationToken).ConfigureAwait(false);
        var recipe = await _studio.RemoveItemAsync(scene, id, cancellationToken).ConfigureAwait(false);
        _map.ItemRemoved(item);
        if (recipe.Input is not null) _map.SourceRemoved(item.Source);
        hold.Recipe = recipe;
        hold.Progress = new ObsItemRestore();
    }

    private async Task PutBackAsync(ItemRef item, ItemHold hold, CancellationToken cancellationToken)
    {
        if (hold.Recipe is not { } recipe || item.Scene.Removed) throw new HistoryCannotApplyException(Gone);
        if (item.Id != 0) return;
        if (recipe.Input is null && recipe.Backup is null && item.Source.Removed) throw new HistoryCannotApplyException(Gone);
        // A picture a refresh left behind must not refuse (or wrongly allow) the put-back, so it is refreshed first.
        // A source that has been deleted since is made again, never matched with a newer one of the same name.
        var deleted = recipe.Input is null && recipe.Backup is not null && item.Source.Removed;
        if (deleted) recipe = recipe with { Input = recipe.Backup, Backup = null };
        if (recipe.Input is not null) await _studio.RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (recipe.Input is not null && hold.Progress.Id == 0 && NameInUse(item.Source.Name)) throw new HistoryBlockedException(HistoryWords.NameTaken(item.Source.Name));
        int now;
        try
        {
            now = await _studio.RestoreItemAsync(Current(item, recipe), hold.Progress, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (recipe.Backup is not null)
        {
            throw new HistoryBlockedException(HistoryWords.NameTaken(item.Source.Name));
        }

        hold.Progress = new ObsItemRestore();
        _map.ItemRestored(item, now);
        if (recipe.Input is not null || (recipe.Backup is not null && item.Source.Removed)) _map.SourceRestored(item.Source);
    }

    // The recipe names things as they were then; they may have been renamed since. A recipe that brings back its own input
    // brings back that input, under the name it has now, and is never pointed at some other source.
    private static ObsItemRecipe Current(ItemRef item, ObsItemRecipe recipe) => recipe with
    {
        SceneName = item.Scene.Name,
        SourceName = item.Source.Name,
        Input = recipe.Input is null ? null : recipe.Input with { Name = item.Source.Name },
        Backup = recipe.Backup is null ? null : recipe.Backup with { Name = item.Source.Name },
    };

    private void RecordAddedItems(string description, ItemRef[] added, bool everywhere)
    {
        var removed = new List<Removal>();
        var source = added[0].Source;
        _history.Record(Entry(description,
            undo: async c =>
            {
                // Items an earlier try already took out stay in the list; ones that were put back since are no longer taken out.
                removed.RemoveAll(r => r.Item.Id != 0);
                var items = added.ToList();
                if (everywhere)
                {
                    await _studio.RefreshAsync(c).ConfigureAwait(false);
                    foreach (var scene in _studio.State.Scenes)
                    {
                        foreach (var i in scene.Items.Where(i => string.Equals(i.SourceName, source.Name, StringComparison.Ordinal)))
                        {
                            items.Add(_map.Item(_map.Scene(scene.Name), i.Id, source));
                        }
                    }
                }

                var any = removed.Count > 0;
                foreach (var item in items.Distinct())
                {
                    if (removed.Any(r => ReferenceEquals(r.Item, item))) continue;
                    if (!Shows(item))
                    {
                        await _studio.RefreshAsync(c).ConfigureAwait(false);
                        if (!Shows(item)) continue;
                    }

                    var hold = new ItemHold();
                    await TakeOutAsync(item, hold, c).ConfigureAwait(false);
                    removed.Add(new Removal(item, hold));
                    any = true;
                }

                if (!any) throw new HistoryCannotApplyException(Gone);
            },
            redo: async c =>
            {
                if (removed.Count == 0) throw new HistoryCannotApplyException(Gone);

                // The one that carries the source's own settings goes first; the rest then share it.
                foreach (var r in removed.OrderBy(r => r.Hold.Recipe?.Input is null))
                {
                    await PutBackAsync(r.Item, r.Hold, c).ConfigureAwait(false);
                }
            },
            SourcesArea));
    }

    private async Task RenameSourceToAsync(SourceRef source, string to, CancellationToken cancellationToken)
    {
        if (source.Removed) throw new HistoryCannotApplyException(Gone);
        if (NameInUse(to)) throw new HistoryBlockedException(HistoryWords.NameTaken(to));
        await _studio.RenameSourceAsync(source.Name, to, cancellationToken).ConfigureAwait(false);
        _map.RenameSource(source, to);
    }

    private async Task PutGameBackAsync(SourceRef game, SourceRef instead, ObsNewSourceType type, List<GamePlace> places, CancellationToken cancellationToken)
    {
        if (game.Removed || instead.Removed) throw new HistoryCannotApplyException(Gone);
        var current = new List<ObsGameFallbackPlace>();
        var live = new List<GamePlace>();
        // A picture read a moment ago may not show the stand-ins yet: look once more before giving up.
        for (var attempt = 0; attempt < 2 && live.Count == 0; attempt++)
        {
            if (attempt == 1) await _studio.RefreshAsync(cancellationToken).ConfigureAwait(false);
            foreach (var place in places)
            {
                if (!Shows(place.Game) || !Shows(place.Instead)) continue;
                current.Add(new ObsGameFallbackPlace(place.Game.Scene.Name, place.Game.Id, place.GameWasEnabled, place.Instead.Id));
                live.Add(place);
            }
        }

        if (current.Count == 0) throw new HistoryCannotApplyException(Gone);
        await _studio.PutGameBackAsync(new ObsGameFallback(game.Name, instead.Name, type, current), cancellationToken).ConfigureAwait(false);
        foreach (var place in live) _map.ItemRemoved(place.Instead);
        _map.SourceRemoved(instead);
    }

    private async Task ShowGameAgainAsync(SourceRef game, SourceRef instead, ObsNewSourceType type, List<GamePlace> places, CancellationToken cancellationToken)
    {
        if (game.Removed) throw new HistoryCannotApplyException(Gone);
        var fallback = await _studio.ShowGameAnotherWayAsync(game.Name, type, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(instead.Name, fallback.NewSourceName, StringComparison.Ordinal)) _map.RenameSource(instead, fallback.NewSourceName);
        _map.SourceRestored(instead);
        foreach (var place in places)
        {
            var again = fallback.Places.FirstOrDefault(p => p.GameItemId == place.Game.Id && string.Equals(p.SceneName, place.Game.Scene.Name, StringComparison.Ordinal));
            if (again is null) continue;
            _map.ItemRestored(place.Instead, again.NewItemId);
        }
    }

    private async Task UnshareAsync(ShareState state, CancellationToken cancellationToken)
    {
        if (state.Keep.Removed) throw new HistoryCannotApplyException(Gone);
        if (state.Pending is null)
        {
            var added = new List<(string SceneName, int ItemId)>();
            foreach (var item in state.Added)
            {
                var (scene, id) = await ResolveAsync(item, cancellationToken).ConfigureAwait(false);
                added.Add((scene, id));
            }

            var removed = state.Copies.Select(c => c.Recipe with
            {
                SceneName = c.Item?.Scene.Name ?? c.Recipe.SceneName,
                SourceName = c.Source.Name,
                Input = c.Recipe.Input is null ? null : c.Recipe.Input with { Name = c.Source.Name },
            }).ToArray();
            state.Pending = new ObsDeviceShare(state.Keep.Name, removed, added);
        }

        var share = state.Pending;
        try
        {
            await _studio.UnshareDeviceAsync(share, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // What was put back stays recorded even when a later part failed.
            for (var i = 0; i < state.Copies.Count; i++)
            {
                var copy = state.Copies[i];
                if (share.NewIds[i] <= 0) continue;
                if (copy.Item is not null) _map.ItemRestored(copy.Item, share.NewIds[i]);
                if (copy.Recipe.Input is not null) _map.SourceRestored(copy.Source);
            }
        }

        foreach (var item in state.Added) _map.ItemRemoved(item);
        state.Pending = null;
    }

    private async Task ShareAgainAsync(ShareState state, CancellationToken cancellationToken)
    {
        if (state.Keep.Removed) throw new HistoryCannotApplyException(Gone);
        var device = state.Device with { KeepName = state.Keep.Name, DuplicateNames = state.Folded.Select(s => s.Name).ToArray() };
        var share = await _studio.ShareDeviceAsync(device, state.Keep.Name, cancellationToken).ConfigureAwait(false);
        // The copies as they are now (muted, moved) are what undo must bring back, matched by the item each one was.
        for (var i = 0; i < state.Copies.Count; i++)
        {
            var copy = state.Copies[i];
            // Item numbers belong to a scene, so a copy is matched on (scene, old id), never the id alone.
            var at = copy.Item is null ? -1 : Enumerable.Range(0, Math.Min(share.OldIds.Length, share.Removed.Count))
                .FirstOrDefault(k => share.OldIds[k] == copy.Item.Id && string.Equals(share.Removed[k].SceneName, copy.Item.Scene.Name, StringComparison.Ordinal), -1);
            if (at >= 0 && at < share.Removed.Count) state.Copies[i] = copy with { Recipe = share.Removed[at] };
        }

        foreach (var copy in state.Copies)
        {
            if (copy.Item is not null) _map.ItemRemoved(copy.Item);
            if (copy.Recipe.Input is not null) _map.SourceRemoved(copy.Source);
        }

        // Several shared items in one scene are matched in order, each result used once.
        var left = share.Added.ToList();
        foreach (var item in state.Added)
        {
            var at = left.FindIndex(a => string.Equals(a.SceneName, item.Scene.Name, StringComparison.Ordinal));
            if (at < 0) continue;
            _map.ItemRestored(item, left[at].ItemId);
            left.RemoveAt(at);
        }
    }

    private string? SourceNameOf(string scene, int itemId) =>
        _studio.State.FindScene(scene)?.Items.FirstOrDefault(i => i.Id == itemId)?.SourceName;

    /// <summary>Says so when the change is to the scene viewers are watching right now.</summary>
    private string Described(string scene, string description) =>
        string.Equals(_studio.State.ProgramScene, scene, StringComparison.Ordinal) ? HistoryWords.OnStream(description) : description;
}
