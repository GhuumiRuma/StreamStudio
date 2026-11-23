using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.History;

/// <summary>
/// Changes to scenes, items and sources in the video engine, each recorded as one entry with a real undo and a real redo.
/// Names and item ids are looked up through <see cref="EngineMap"/> when an entry is replayed, so an entry still finds its
/// scene after a later rename, and its item after an earlier entry put it back under a new id. Switching the scene viewers
/// see and selecting a scene are live controls and never come through here.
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
    private readonly Dictionary<string, IReadOnlyList<ObsSceneItem>> _ids = new(StringComparer.Ordinal);

    public EngineChanges(IObsStudio studio, IUndoHistory history, EngineMap map, IStudioService? texts = null, ISettingsService? settings = null)
    {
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

    /// <summary>Adds a scene. Returns the name it got.</summary>
    public Task<string> AddSceneAsync(string name, bool includeOverlay, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.AddedScene(name), async ct =>
        {
            var created = await _studio.AddSceneAsync(name, includeOverlay, ct).ConfigureAwait(false);
            _map.Appeared(created);
            var at = created;
            _history.Record(Entry(HistoryWords.AddedScene(created),
                undo: async c => await _studio.RemoveSceneAsync(_map.Name(at), c).ConfigureAwait(false),
                redo: async c =>
                {
                    var again = await _studio.AddSceneAsync(_map.Name(at), includeOverlay, c).ConfigureAwait(false);
                    _map.Renamed(at, again);
                }));
            return created;
        }, cancellationToken);

    public Task RenameSceneAsync(string name, string newName, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.RenamedScene(name, newName), async ct =>
        {
            await _studio.RenameSceneAsync(name, newName, ct).ConfigureAwait(false);
            _map.Renamed(name, newName);
            _settings?.Update(s =>
            {
                foreach (var group in s.SceneGroups)
                {
                    var i = group.Scenes.IndexOf(name);
                    if (i >= 0 && !group.Scenes.Contains(newName, StringComparer.Ordinal)) group.Scenes[i] = newName;
                }
            });
            _history.Record(Entry(HistoryWords.RenamedScene(name, newName),
                undo: async c => await RenameBackAsync(newName, name, c).ConfigureAwait(false),
                redo: async c => await RenameBackAsync(name, newName, c).ConfigureAwait(false)));
            return true;
        }, cancellationToken);

    /// <summary>Makes a copy of a scene (and of the texts and banners that show in it). Returns the copy's name.</summary>
    public Task<string> DuplicateSceneAsync(string name, string newName, CancellationToken cancellationToken = default) =>
        _history.RunActionAsync(ScenesArea, HistoryWords.DuplicatedScene(name), async ct =>
        {
            var copy = await _studio.DuplicateSceneAsync(name, newName, ct).ConfigureAwait(false);
            _map.Appeared(copy);
            var at = copy;
            ObsSceneRecipe? recipe = null;
            _history.Record(Entry(HistoryWords.DuplicatedScene(name),
                undo: async c => recipe = await RemoveRememberingAsync(_map.Name(at), c).ConfigureAwait(false),
                redo: async c =>
                {
                    if (recipe is null) throw new HistoryCannotApplyException(Gone);
                    await RestoreRememberingAsync(recipe, c).ConfigureAwait(false);
                }));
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
            var recipe = await RemoveRememberingAsync(name, ct).ConfigureAwait(false);
            _history.Record(Entry(HistoryWords.DeletedScene(name),
                undo: async c => await RestoreRememberingAsync(recipe, c).ConfigureAwait(false),
                redo: async c => recipe = await RemoveRememberingAsync(_map.Name(recipe.Name), c).ConfigureAwait(false)));
            return true;
        }, cancellationToken);

    internal static string Gone => "What this changed isn’t there any more.";

    internal DelegateEntry Entry(string description, Func<CancellationToken, Task> undo, Func<CancellationToken, Task> redo, string area = ScenesArea) =>
        new(description, area, c => UndoFailures.RunAsync(() => undo(c), Gone), c => UndoFailures.RunAsync(() => redo(c), Gone)) { UsesEngine = true };

    private async Task RenameBackAsync(string from, string to, CancellationToken cancellationToken)
    {
        var current = _map.Name(from);
        await _studio.RenameSceneAsync(current, to, cancellationToken).ConfigureAwait(false);
        _map.Renamed(current, to);
    }

    /// <summary>Deletes a scene and remembers which ids its items had, so the ones restored later can be found.</summary>
    private async Task<ObsSceneRecipe> RemoveRememberingAsync(string name, CancellationToken cancellationToken)
    {
        var items = _studio.State.FindScene(name)?.Items ?? [];
        var recipe = await _studio.RemoveSceneAsync(name, cancellationToken).ConfigureAwait(false);
        lock (_ids) _ids[recipe.Name] = items;
        return recipe;
    }

    private async Task RestoreRememberingAsync(ObsSceneRecipe recipe, CancellationToken cancellationToken)
    {
        await _studio.RestoreSceneAsync(recipe, cancellationToken).ConfigureAwait(false);
        _map.Appeared(recipe.Name);
        IReadOnlyList<ObsSceneItem>? before;
        lock (_ids) _ids.Remove(recipe.Name, out before);
        if (before is null || _studio.State.FindScene(recipe.Name) is not { } scene) return;

        // The restored scene numbers its items afresh: match each old item to the new one showing the same source, in order.
        var taken = new HashSet<int>();
        foreach (var old in before.OrderBy(i => i.Index))
        {
            var match = scene.Items.OrderBy(i => i.Index).FirstOrDefault(i => !taken.Contains(i.Id) && string.Equals(i.SourceName, old.SourceName, StringComparison.Ordinal));
            if (match is null) continue;
            taken.Add(match.Id);
            _map.ItemRecreated(recipe.Name, old.Id, match.Id);
        }
    }
}
