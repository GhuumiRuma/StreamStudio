using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.History;

/// <summary>
/// Changes to scenes, items and sources in the video engine, each recorded as one entry with a real undo and a real redo.
/// An entry holds <see cref="SceneRef"/>, <see cref="SourceRef"/> and <see cref="ItemRef"/> objects from <see cref="EngineMap"/>
/// rather than names and numbers, so it still finds its scene after a later rename, its item after an earlier entry put it
/// back under a new number, and never mistakes a new thing that took an old name for the old one. Before an entry acts on an item
/// it checks that the item at that number still shows the source it expects; if not, the entry is gone and greys out.
/// Switching the scene viewers see and selecting a scene are live controls and never come through here.
/// </summary>
public sealed partial class EngineChanges
{
    public const string ScenesArea = "scenes";
    public const string SourcesArea = "sources";

    private readonly IObsStudio _studio;
    private readonly IUndoHistory _history;
    private readonly EngineMap _map;
    private readonly IStudioService? _texts;
    private readonly ISettingsService? _settings;
    private readonly IObsAudio? _audio;

    public EngineChanges(IObsStudio studio, IUndoHistory history, EngineMap map, IStudioService? texts = null, ISettingsService? settings = null, IObsAudio? audio = null)
    {
        _audio = audio;
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(map);
        _studio = studio;
        _history = history;
        _map = map;
        _texts = texts;
        _settings = settings;
    }

    public EngineMap Map => _map;

    internal static string Gone => "What this changed isn’t there any more.";

    /// <summary>Adds a scene. Returns the name it got.</summary>
    public Task<string> AddSceneAsync(string name, bool includeOverlay, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.AddedScene(name), async ct =>
        {
            var created = await _studio.AddSceneAsync(name, includeOverlay, ct).ConfigureAwait(false);
            var slot = new SceneSlot(_map.NewScene(created));
            _history.Record(Entry(HistoryWords.AddedScene(created),
                undo: c => RemoveSlotAsync(slot, initial: false, c),
                redo: c => RestoreSlotAsync(slot, c),
                blocker: undo => undo ? OnStream(slot.Ref) : null));
            return created;
        }, cancellationToken);

    public Task RenameSceneAsync(string name, string newName, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.RenamedScene(name, newName), async ct =>
        {
            var scene = _map.Scene(name);
            await _studio.RenameSceneAsync(name, newName, ct).ConfigureAwait(false);
            _map.RenameScene(scene, newName);
            _settings?.Update(s =>
            {
                foreach (var group in s.SceneGroups)
                {
                    var i = group.Scenes.IndexOf(name);
                    if (i >= 0 && !group.Scenes.Contains(newName, StringComparer.Ordinal)) group.Scenes[i] = newName;
                }
            });
            _history.Record(Entry(HistoryWords.RenamedScene(name, newName),
                undo: c => RenameSceneBackAsync(scene, name, c),
                redo: c => RenameSceneBackAsync(scene, newName, c)));
            return true;
        }, cancellationToken);

    /// <summary>Makes a copy of a scene (and of the texts and banners that show in it). Returns the copy's name.</summary>
    public Task<string> DuplicateSceneAsync(string name, string newName, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.DuplicatedScene(name), async ct =>
        {
            var copy = await _studio.DuplicateSceneAsync(name, newName, ct).ConfigureAwait(false);
            var slot = new SceneSlot(_map.NewScene(copy));
            _history.Record(Entry(HistoryWords.DuplicatedScene(name),
                undo: c => RemoveSlotAsync(slot, initial: false, c),
                redo: c => RestoreSlotAsync(slot, c),
                blocker: undo => undo ? OnStream(slot.Ref) : null));
            if (_texts is not null && SceneVisibility.IsUsed(_texts.Current, name))
            {
                _texts.Update(StudioAreas.Texts, s => SceneVisibility.CopyScene(s, name, copy));
            }

            return copy;
        }, cancellationToken);

    /// <summary>Deletes a scene. Undo puts it back with the same name, items and places.</summary>
    public Task RemoveSceneAsync(string name, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.DeletedScene(name), async ct =>
        {
            var slot = new SceneSlot(_map.Scene(name));
            await RemoveSlotAsync(slot, initial: true, ct).ConfigureAwait(false);
            _history.Record(Entry(HistoryWords.DeletedScene(name),
                undo: c => RestoreSlotAsync(slot, c),
                redo: c => RemoveSlotAsync(slot, initial: false, c),
                blocker: undo => undo ? null : OnStream(slot.Ref)));
            return true;
        }, cancellationToken);

    internal DelegateEntry Entry(string description, Func<CancellationToken, Task> undo, Func<CancellationToken, Task> redo, string area = ScenesArea, Func<bool, string?>? blocker = null) =>
        new(description, area, c => UndoFailures.RunAsync(() => undo(c), Gone), c => UndoFailures.RunAsync(() => redo(c), Gone), blocker: blocker) { UsesEngine = true };

    /// <summary>The plain reason a scene can't be deleted while viewers are watching it, or null.</summary>
    private string? OnStream(SceneRef scene) =>
        !scene.Removed && string.Equals(_studio.State.ProgramScene, scene.Name, StringComparison.Ordinal) ? ObsStudioService.SceneOnStream : null;

    /// <summary>True when a source, an input or a scene already has this name (apart from the scene a half-done restore is rebuilding).</summary>
    private bool NameInUse(string name, string? exceptScene = null) =>
        _studio.State.Inputs.Any(i => string.Equals(i.Name, name, StringComparison.Ordinal)) ||
        _studio.State.Scenes.Any(s => (!string.Equals(s.Name, exceptScene, StringComparison.Ordinal) && string.Equals(s.Name, name, StringComparison.Ordinal)) ||
            s.Items.Any(i => string.Equals(i.SourceName, name, StringComparison.Ordinal)));

    private async Task RenameSceneBackAsync(SceneRef scene, string to, CancellationToken cancellationToken)
    {
        if (scene.Removed) throw new HistoryCannotApplyException(Gone);
        if (_studio.State.FindScene(to) is not null) throw new HistoryBlockedException(HistoryWords.NameTaken(to));
        await _studio.RenameSceneAsync(scene.Name, to, cancellationToken).ConfigureAwait(false);
        _map.RenameScene(scene, to);
    }

    /// <summary>A deleted scene: its recipe, its items' references (bottom first) and how far putting it back has got.</summary>
    private sealed class SceneSlot(SceneRef scene)
    {
        public SceneRef Ref { get; } = scene;

        public ObsSceneRecipe? Recipe { get; set; }

        public ItemRef[] Items { get; set; } = [];

        public ObsSceneRestore? Progress { get; set; }

        /// <summary>The recipe items (by position) that can be put back; set when the first try starts.</summary>
        public int[]? Kept { get; set; }

        /// <summary>The sources the scene's deletion took out of the engine with it.</summary>
        public SourceRef[] Own { get; set; } = [];
    }

    private ItemRef[] ItemsOf(SceneRef scene, ObsScene? state) =>
        state?.Items.Where(i => !i.IsGroup).OrderBy(i => i.Index).Select(i => _map.Item(scene, i.Id, _map.Source(i.SourceName))).ToArray() ?? [];

    private async Task RemoveSlotAsync(SceneSlot slot, bool initial, CancellationToken cancellationToken)
    {
        if (slot.Ref.Removed) throw new HistoryCannotApplyException(Gone);
        await _studio.RefreshAsync(cancellationToken).ConfigureAwait(false);
        var state = _studio.State.FindScene(slot.Ref.Name);
        if (state is null && !initial) throw new HistoryCannotApplyException(Gone);
        var items = ItemsOf(slot.Ref, state);
        var recipe = await _studio.RemoveSceneAsync(slot.Ref.Name, cancellationToken).ConfigureAwait(false);
        _map.SceneRemoved(slot.Ref);
        var own = recipe.Items.Where(i => i.Input is not null).Select(i => _map.Source(i.Input!.Name)).Distinct().ToArray();
        foreach (var source in own) _map.SourceRemoved(source);
        slot.Recipe = recipe;
        slot.Items = items;
        slot.Own = own;
        slot.Progress = null;
        slot.Kept = null;
    }

    private async Task RestoreSlotAsync(SceneSlot slot, CancellationToken cancellationToken)
    {
        if (slot.Recipe is not { } full) throw new HistoryCannotApplyException(Gone);
        // A shared source that was removed since can't be put back as itself, and is never swapped for whatever has its old name.
        slot.Kept ??= Enumerable.Range(0, full.Items.Count)
            .Where(i => i >= slot.Items.Length || full.Items[i].Input is not null || !slot.Items[i].Source.Removed || slot.Own.Contains(slot.Items[i].Source))
            .ToArray();
        var kept = slot.Kept;
        var recipe = Current(slot, full, kept);
        var progress = slot.Progress ??= new ObsSceneRestore(recipe.Items.Count);
        // A picture a refresh left behind must not refuse the name check below, so it is brought up to date first.
        if (recipe.Items.Any(i => i.Input is not null)) await _studio.RefreshAsync(cancellationToken).ConfigureAwait(false);
        for (var k = 0; k < recipe.Items.Count; k++)
        {
            var item = recipe.Items[k];
            if (item.Input is null || progress.ItemIds[k] != 0 || progress.Parts[k].Id != 0) continue;
            if (NameInUse(item.SourceName, progress.Name)) throw new HistoryBlockedException(HistoryWords.NameTaken(item.SourceName));
        }

        var used = await _studio.RestoreSceneAsync(recipe, progress, cancellationToken).ConfigureAwait(false);
        _map.SceneRestored(slot.Ref, used);
        foreach (var source in slot.Own) _map.SourceRestored(source);
        for (var i = 0; i < slot.Items.Length; i++)
        {
            var at = Array.IndexOf(kept, i);
            if (at >= 0 && progress.ItemIds[at] != 0) _map.ItemRestored(slot.Items[i], progress.ItemIds[at]);
            else if (at < 0) slot.Items[i].Gone = true;
        }

        slot.Recipe = null;
    }

    // The recipe names things as they were when the scene went; a source may have been renamed since (before it went, never after).
    private static ObsSceneRecipe Current(SceneSlot slot, ObsSceneRecipe recipe, int[] kept) => recipe with
    {
        Name = slot.Ref.Name,
        Items = kept.Select(i =>
        {
            var item = recipe.Items[i];
            var name = i < slot.Items.Length ? slot.Items[i].Source.Name : item.SourceName;
            return item with { SceneName = slot.Ref.Name, SourceName = name, Input = item.Input is null ? null : item.Input with { Name = name }, Backup = item.Backup is null ? null : item.Backup with { Name = name } };
        }).ToArray(),
    };
}
