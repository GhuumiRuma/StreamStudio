using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs;

/// <summary>A hidden source the "Add a source" wizard made so it can ask OBS for its device list. Finished or cancelled by the wizard.</summary>
public sealed record ObsSourceDraft(ObsNewSourceType Type, string InputName, string InputKind, string SceneName, int SceneItemId);

/// <summary>What happened when the overlay was added to scenes.</summary>
public sealed record ObsOverlayAddResult(int Added, IReadOnlyList<string> Failed)
{
    /// <summary>The scene and item id of each overlay item this call added, so undo takes out only those.</summary>
    public IReadOnlyList<(string SceneName, int ItemId)> Items { get; init; } = [];
}

/// <summary>A game that blocks game capture, swapped for its window or the whole screen, with what's needed to put it back.</summary>
public sealed record ObsGameFallback(string GameSourceName, string NewSourceName, ObsNewSourceType Type, IReadOnlyList<ObsGameFallbackPlace> Places);

/// <summary>One scene where the swap happened: the game's item (and whether it was showing) and the item now in its place.</summary>
public sealed record ObsGameFallbackPlace(string SceneName, int GameItemId, bool GameWasEnabled, int NewItemId);

/// <summary>
/// Scenes, sources and layout in OBS, kept in sync with OBS (including changes made in OBS itself).
/// Every method needs a connection: they throw <see cref="ObsException"/> when OBS isn't connected,
/// <see cref="ObsRequestException"/> when OBS says no, and <see cref="InvalidOperationException"/> with a
/// plain-language message when Stream Studio refuses (e.g. deleting the scene viewers are watching).
/// </summary>
public interface IObsStudio
{
    ObsStudioState State { get; }

    /// <summary>Goes up each time the connection to the video engine starts or ends. Undo entries made in an older session can't be replayed.</summary>
    long SessionGeneration => 0;

    /// <summary>Raised on a background thread whenever <see cref="State"/> changes.</summary>
    event EventHandler? StateChanged;

    /// <summary>Re-reads everything from OBS.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>Which scene "What's in this scene" shows. Null follows the scene viewers see.</summary>
    void SelectScene(string? sceneName);

    /// <summary>
    /// Asks OBS for every move/resize made in OBS (high-volume), while the arrange editor is open, and reads the
    /// positions fresh once, in case something moved before. Dispose to stop.
    /// </summary>
    IDisposable WatchTransforms();

    /// <summary>Input kinds this OBS has (for "App audio" and the newest text source), loaded once per connection.</summary>
    Task<IReadOnlyCollection<string>> GetInputKindsAsync(CancellationToken cancellationToken = default);

    // Scenes
    Task SwitchToSceneAsync(string sceneName, CancellationToken cancellationToken = default);
    /// <summary>Shows a scene, or switches to an empty picture when it is already showing.</summary>
    Task ToggleOutputSceneAsync(string sceneName, CancellationToken cancellationToken = default);
    Task<ObsSceneTransitionState> GetSceneTransitionsAsync(CancellationToken cancellationToken = default);
    Task SetSceneTransitionAsync(string transitionName, int durationMs, CancellationToken cancellationToken = default);
    Task SetStudioModeAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<string> AddSceneAsync(string sceneName, bool includeOverlay, CancellationToken cancellationToken = default);
    Task RenameSceneAsync(string sceneName, string newName, CancellationToken cancellationToken = default);
    Task<string> DuplicateSceneAsync(string sceneName, string newName, CancellationToken cancellationToken = default);
    Task<ObsSceneRecipe> RemoveSceneAsync(string sceneName, CancellationToken cancellationToken = default);
    Task RestoreSceneAsync(ObsSceneRecipe recipe, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a deleted scene back, keeping in <paramref name="progress"/> what it got done, so trying again carries on with the
    /// half-restored scene. Returns the name it ended up with (a new one when another scene took the old name).
    /// </summary>
    Task<string> RestoreSceneAsync(ObsSceneRecipe recipe, ObsSceneRestore progress, CancellationToken cancellationToken = default);

    // Items in a scene
    Task SetItemEnabledAsync(string sceneName, int itemId, bool enabled, CancellationToken cancellationToken = default);
    Task SetItemLockedAsync(string sceneName, int itemId, bool locked, CancellationToken cancellationToken = default);

    /// <summary>Moves an item towards the top (+1) or the bottom (-1) of the scene.</summary>
    Task MoveItemAsync(string sceneName, int itemId, int steps, CancellationToken cancellationToken = default);
    Task SetItemIndexAsync(string sceneName, int itemId, int index, CancellationToken cancellationToken = default);
    Task RenameSourceAsync(string sourceName, string newName, CancellationToken cancellationToken = default);
    Task<ObsItemRecipe> RemoveItemAsync(string sceneName, int itemId, CancellationToken cancellationToken = default);
    Task<int> RestoreItemAsync(ObsItemRecipe recipe, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RestoreItemAsync(ObsItemRecipe, CancellationToken)"/>, but records how far it got so a retry finishes the same item.</summary>
    Task<int> RestoreItemAsync(ObsItemRecipe recipe, ObsItemRestore progress, CancellationToken cancellationToken = default) => RestoreItemAsync(recipe, cancellationToken);
    /// <summary>
    /// Adds a source from another scene. Visual sources are created hidden and placed before
    /// <paramref name="enabled"/> decides whether viewers see them.
    /// </summary>
    Task<int> AddExistingSourceAsync(string sceneName, string sourceName, CancellationToken cancellationToken = default, bool enabled = true);
    Task SetTransformAsync(string sceneName, int itemId, ObsTransform transform, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves several items at once, in one round trip. Items that aren't in the scene any more are skipped. When some
    /// moves fail, the others still happen and the first failure is thrown.
    /// </summary>
    Task SetTransformsAsync(string sceneName, IReadOnlyList<ObsItemTransform> transforms, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the scene's items in this front-to-back order (bottom first, like <see cref="ObsSceneItem.Index"/>). Ids that
    /// aren't in the scene are ignored, and items missing from the list keep their places.
    /// </summary>
    Task SetItemOrderAsync(string sceneName, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken = default);

    /// <summary>Applies a one-click layout and returns the transform it replaced (for undo).</summary>
    Task<ObsTransform> ApplyLayoutAsync(string sceneName, int itemId, ObsLayoutPreset preset, CancellationToken cancellationToken = default);

    // Sources
    Task<IReadOnlyList<ObsListItem>> GetListItemsAsync(string inputName, string propertyName, CancellationToken cancellationToken = default);

    /// <summary>The input's settings merged over OBS's defaults for its kind.</summary>
    Task<JsonElement> GetInputSettingsAsync(string inputName, CancellationToken cancellationToken = default);
    Task SetInputSettingsAsync(string inputName, JsonObject settings, CancellationToken cancellationToken = default);
    Task<ObsPropertyForm> GetSourcePropertiesFormAsync(string inputName, string? filterName = null, CancellationToken cancellationToken = default);
    Task PressSourcePropertiesButtonAsync(string inputName, string propertyName, string? filterName = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetSourceFilterKindsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ObsSourceFilterInfo>> GetSourceFiltersAsync(string sourceName, CancellationToken cancellationToken = default);
    Task<JsonElement> GetSourceFilterDefaultSettingsAsync(string filterKind, CancellationToken cancellationToken = default);
    Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings = null, CancellationToken cancellationToken = default);

    /// <summary>Makes an effect straight at its place and state (used when an undo puts one back), so it never shows in the wrong spot.</summary>
    Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings, int index, bool enabled, CancellationToken cancellationToken = default);
    Task SetSourceFilterSettingsAsync(string sourceName, string filterName, JsonObject settings, CancellationToken cancellationToken = default);
    Task SetSourceFilterEnabledAsync(string sourceName, string filterName, bool enabled, CancellationToken cancellationToken = default);
    Task SetSourceFilterIndexAsync(string sourceName, string filterName, int index, CancellationToken cancellationToken = default);
    Task RemoveSourceFilterAsync(string sourceName, string filterName, CancellationToken cancellationToken = default);

    /// <summary>Asks a source to open its device again, used after another app releases a camera or capture card.</summary>
    Task TryReopenInputAsync(string inputName, CancellationToken cancellationToken = default);

    /// <summary>Cameras and capture cards that were added as more than one source (each copy opens the device).</summary>
    Task<IReadOnlyList<ObsDuplicateDevice>> FindDuplicateDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Points every scene item of the copies at one source (<paramref name="keepName"/>, by default the suggested one), keeping each item's place and settings, then removes the copies. The kept source keeps its own set-up; nothing is merged.</summary>
    Task<ObsDeviceShare> ShareDeviceAsync(ObsDuplicateDevice duplicate, string? keepName = null, CancellationToken cancellationToken = default);

    Task UnshareDeviceAsync(ObsDeviceShare share, CancellationToken cancellationToken = default);

    /// <summary>
    /// For a game that blocks game capture: puts the game's window (<see cref="ObsNewSourceType.Window"/>, only when the
    /// game source is set to one window) or the main screen (<see cref="ObsNewSourceType.Screen"/>) in the game's spot in
    /// every scene that has the game, just above it, and hides the game.
    /// </summary>
    Task<ObsGameFallback> ShowGameAnotherWayAsync(string gameSourceName, ObsNewSourceType instead, CancellationToken cancellationToken = default);

    /// <summary>Undoes <see cref="ShowGameAnotherWayAsync"/>: takes the stand-in out and shows the game wherever it was showing.</summary>
    Task PutGameBackAsync(ObsGameFallback fallback, CancellationToken cancellationToken = default);

    /// <summary>The device/screen/window choices for a wizard type, from an existing source of that kind or a hidden draft.</summary>
    Task<(IReadOnlyList<ObsListItem> Items, ObsSourceDraft? Draft)> GetDeviceChoicesAsync(ObsNewSourceType type, string sceneName, CancellationToken cancellationToken = default);

    /// <summary>Asks <paramref name="inputName"/> (for example a draft) for the current choices again ("Look again").</summary>
    Task<IReadOnlyList<ObsListItem>> ListDeviceChoicesAsync(ObsNewSourceType type, string inputName, CancellationToken cancellationToken = default);
    Task CancelDraftAsync(ObsSourceDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Adds a source (finishing <paramref name="draft"/> when given) and places it. Returns the new scene item id.</summary>
    Task<int> AddSourceAsync(string sceneName, ObsNewSource source, ObsSourceDraft? draft = null, CancellationToken cancellationToken = default);

    /// <summary>Puts the Stream Studio overlay at the top of every listed scene (all scenes missing it when null).</summary>
    Task<ObsOverlayAddResult> AddOverlayToScenesAsync(IReadOnlyCollection<string>? sceneNames = null, CancellationToken cancellationToken = default);

    /// <summary>Opens OBS's own settings window for a source (obs-websocket 5.0+, so OBS 28 and newer). False when it can't.</summary>
    Task<bool> OpenSourcePropertiesAsync(string inputName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds cameras whose device OBS can't find ("Camera not found"). Runs by itself after each refresh. Checks each
    /// camera once per connection, and cameras already marked missing every time, unless forced.
    /// </summary>
    Task CheckCamerasAsync(bool force = false, CancellationToken cancellationToken = default);
}
