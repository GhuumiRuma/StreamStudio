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
        var description = Described(scene, HistoryWords.RemovedItem(SourceNameOf(scene, itemId)));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var recipe = await _studio.RemoveItemAsync(scene, itemId, ct).ConfigureAwait(false);
            _history.Record(Entry(description,
                undo: async c => await PutBackAsync(scene, itemId, recipe, c).ConfigureAwait(false),
                redo: async c => recipe = await _studio.RemoveItemAsync(_map.Name(scene), _map.ItemId(scene, itemId), c).ConfigureAwait(false),
                SourcesArea));
            return true;
        }, cancellationToken);
    }

    /// <summary>Puts a source that is already in another scene into this one. Returns the new item's id.</summary>
    public Task<int> AddExistingSourceAsync(string scene, string sourceName, CancellationToken cancellationToken = default)
    {
        var description = Described(scene, HistoryWords.AddedSource(sourceName));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var id = await _studio.AddExistingSourceAsync(scene, sourceName, ct).ConfigureAwait(false);
            if (id > 0) RecordAdded(description, scene, id);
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
            if (overlay) RecordAdded(description, scene, id);
            else RecordAddedEverywhere(description, source.Name, scene, id);
            return id;
        }, cancellationToken);
    }

    /// <summary>Renames a source (in every scene that shows it).</summary>
    public Task RenameSourceAsync(string sourceName, string newName, CancellationToken cancellationToken = default)
    {
        var description = HistoryWords.RenamedSource(sourceName, newName);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            await _studio.RenameSourceAsync(sourceName, newName, ct).ConfigureAwait(false);
            _map.Renamed(sourceName, newName);
            _history.Record(Entry(description,
                undo: async c => await RenameSourceAsync_(newName, sourceName, c).ConfigureAwait(false),
                redo: async c => await RenameSourceAsync_(sourceName, newName, c).ConfigureAwait(false),
                SourcesArea));
            return true;
        }, cancellationToken);
    }

    /// <summary>Puts the overlay on top of scenes that lack it. Undo takes it off again; redo puts it back on.</summary>
    public Task<ObsOverlayAddResult> AddOverlayAsync(IReadOnlyCollection<string> scenes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        return _history.RunActionAsync(SourcesArea, HistoryWords.AddedOverlay(scenes.ToArray()), async ct =>
        {
            var result = await _studio.AddOverlayToScenesAsync(scenes, ct).ConfigureAwait(false);
            var added = scenes.Where(s => !result.Failed.Contains(s)).ToArray();
            if (result.Added > 0 && added.Length > 0)
            {
                var overlay = _studio.State.OverlaySourceName;
                var description = HistoryWords.AddedOverlay(added);
                var recipes = new List<ObsItemRecipe>();
                _history.Record(Entry(description,
                    undo: async c =>
                    {
                        // The engine's own numbering for the new items may not be in the local picture yet.
                        await _studio.RefreshAsync(c).ConfigureAwait(false);
                        recipes.Clear();
                        foreach (var scene in added.Select(_map.Name))
                        {
                            var items = _studio.State.FindScene(scene)?.Items.Where(i => string.Equals(i.SourceName, overlay, StringComparison.Ordinal)).ToArray() ?? [];
                            foreach (var item in items) recipes.Add(await _studio.RemoveItemAsync(scene, item.Id, c).ConfigureAwait(false));
                        }
                    },
                    redo: async c => await _studio.AddOverlayToScenesAsync(added.Select(_map.Name).ToArray(), c).ConfigureAwait(false),
                    SourcesArea));
            }

            return result;
        }, cancellationToken);
    }

    /// <summary>Shows a game another way (its window or the whole screen) where the game itself can't be captured.</summary>
    public Task<ObsGameFallback> ShowGameAnotherWayAsync(string game, ObsNewSourceType instead, string description, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var fallback = await _studio.ShowGameAnotherWayAsync(game, instead, ct).ConfigureAwait(false);
            _history.Record(Entry(description,
                undo: async c => await _studio.PutGameBackAsync(fallback, c).ConfigureAwait(false),
                redo: async c => fallback = await _studio.ShowGameAnotherWayAsync(_map.Name(game), instead, c).ConfigureAwait(false),
                SourcesArea));
            return fallback;
        }, cancellationToken);

    /// <summary>Makes two sources that use the same camera into one shared source. Undo unshares them.</summary>
    public Task<ObsDeviceShare> ShareDeviceAsync(ObsDuplicateDevice device, string keepName, string description, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var share = await _studio.ShareDeviceAsync(device, keepName, ct).ConfigureAwait(false);
            _history.Record(Entry(description,
                undo: async c => await _studio.UnshareDeviceAsync(share, c).ConfigureAwait(false),
                redo: async c => share = await _studio.ShareDeviceAsync(device, keepName, c).ConfigureAwait(false),
                SourcesArea));
            return share;
        }, cancellationToken);

    private Task SwitchAsync(string scene, int itemId, bool value, Func<string, string> words, Func<string, int, bool, CancellationToken, Task> apply, CancellationToken cancellationToken)
    {
        var description = Described(scene, words(SourceNameOf(scene, itemId)));
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            await apply(scene, itemId, value, ct).ConfigureAwait(false);
            _history.Record(Entry(description,
                undo: c => apply(_map.Name(scene), _map.ItemId(scene, itemId), !value, c),
                redo: c => apply(_map.Name(scene), _map.ItemId(scene, itemId), value, c),
                SourcesArea));
            return true;
        }, cancellationToken);
    }

    private void RecordAdded(string description, string scene, int itemId)
    {
        ObsItemRecipe? recipe = null;
        _history.Record(Entry(description,
            undo: async c => recipe = await _studio.RemoveItemAsync(_map.Name(scene), _map.ItemId(scene, itemId), c).ConfigureAwait(false),
            redo: async c =>
            {
                if (recipe is null) throw new HistoryCannotApplyException(Gone);
                await PutBackAsync(scene, itemId, recipe, c).ConfigureAwait(false);
            },
            SourcesArea));
    }

    private void RecordAddedEverywhere(string description, string sourceName, string scene, int itemId)
    {
        var removed = new List<(string Scene, int Id, ObsItemRecipe Recipe)>();
        _history.Record(Entry(description,
            undo: async c =>
            {
                removed.Clear();
                await _studio.RefreshAsync(c).ConfigureAwait(false);
                var name = _map.Name(sourceName);
                var items = _studio.State.Scenes
                    .SelectMany(s => s.Items.Where(i => string.Equals(i.SourceName, name, StringComparison.Ordinal)).Select(i => (Scene: s.Name, i.Id)))
                    .ToList();
                if (items.Count == 0) items.Add((_map.Name(scene), _map.ItemId(scene, itemId)));
                foreach (var (at, id) in items)
                {
                    removed.Add((at, id, await _studio.RemoveItemAsync(at, id, c).ConfigureAwait(false)));
                }
            },
            redo: async c =>
            {
                if (removed.Count == 0) throw new HistoryCannotApplyException(Gone);

                // The one that carries the source's own settings goes first; the rest then share it.
                foreach (var (at, id, recipe) in removed.OrderBy(r => r.Recipe.Input is null))
                {
                    var now = await _studio.RestoreItemAsync(Current(recipe), c).ConfigureAwait(false);
                    _map.ItemRecreated(at, id, now);
                }
            },
            SourcesArea));
    }

    private async Task PutBackAsync(string scene, int itemId, ObsItemRecipe recipe, CancellationToken cancellationToken)
    {
        var was = _map.ItemId(scene, itemId);
        var now = await _studio.RestoreItemAsync(Current(recipe), cancellationToken).ConfigureAwait(false);
        _map.ItemRecreated(_map.Name(scene), was, now);
    }

    // A recipe names its scene and source as they were then; they may have been renamed since.
    private ObsItemRecipe Current(ObsItemRecipe recipe) => recipe with
    {
        SceneName = _map.Name(recipe.SceneName),
        SourceName = _map.Name(recipe.SourceName),
        Input = recipe.Input is null ? null : recipe.Input with { Name = _map.Name(recipe.Input.Name) },
    };

    private async Task RenameSourceAsync_(string from, string to, CancellationToken cancellationToken)
    {
        var current = _map.Name(from);
        await _studio.RenameSourceAsync(current, to, cancellationToken).ConfigureAwait(false);
        _map.Renamed(current, to);
    }

    private string SourceNameOf(string scene, int itemId) =>
        _studio.State.FindScene(scene)?.Items.FirstOrDefault(i => i.Id == itemId)?.SourceName ?? "it";

    /// <summary>Says so when the change is to the scene viewers are watching right now.</summary>
    private string Described(string scene, string description) =>
        string.Equals(_studio.State.ProgramScene, scene, StringComparison.Ordinal) ? HistoryWords.OnStream(description) : description;
}
