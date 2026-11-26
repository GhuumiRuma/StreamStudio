using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs.Requests;

internal sealed record GetSceneList : ObsRequest;
internal sealed record GetStudioModeEnabled : ObsRequest;
internal sealed record SetStudioModeEnabled(bool StudioModeEnabled) : ObsRequest;
internal sealed record SetCurrentProgramScene(string SceneName) : ObsRequest;
internal sealed record CreateScene(string SceneName) : ObsRequest;
internal sealed record RemoveScene(string SceneName) : ObsRequest;
internal sealed record SetSceneName(string SceneName, string NewSceneName) : ObsRequest;
internal sealed record GetSceneTransitionList : ObsRequest;
internal sealed record GetCurrentSceneTransition : ObsRequest;
internal sealed record SetCurrentSceneTransition(string TransitionName) : ObsRequest;
internal sealed record SetCurrentSceneTransitionDuration(int TransitionDuration) : ObsRequest;

internal sealed record GetSceneItemList(string SceneName) : ObsRequest;
internal sealed record GetGroupSceneItemList(string SceneName) : ObsRequest;
internal sealed record GetSceneItemId(string SceneName, string SourceName) : ObsSceneItemRequest;
internal sealed record CreateSceneItem(string SceneName, string SourceName, bool SceneItemEnabled) : ObsSceneItemRequest;
internal sealed record DuplicateSceneItem(string SceneName, int SceneItemId, string DestinationSceneName) : ObsSceneItemRequest;
internal sealed record RemoveSceneItem(string SceneName, int SceneItemId) : ObsRequest;
internal sealed record SetSceneItemEnabled(string SceneName, int SceneItemId, bool SceneItemEnabled) : ObsRequest;
internal sealed record SetSceneItemLocked(string SceneName, int SceneItemId, bool SceneItemLocked) : ObsRequest;
internal sealed record SetSceneItemIndex(string SceneName, int SceneItemId, int SceneItemIndex) : ObsRequest;
internal sealed record GetSceneItemTransform(string SceneName, int SceneItemId) : ObsRequest;
internal sealed record SetSceneItemTransform(string SceneName, int SceneItemId, JsonObject SceneItemTransform) : ObsRequest;
internal sealed record GetSceneItemBlendMode(string SceneName, int SceneItemId) : ObsRequest;
internal sealed record SetSceneItemBlendMode(string SceneName, int SceneItemId, string SceneItemBlendMode) : ObsRequest;
internal sealed record GetSceneItemExtras(string SceneName, int SceneItemId) : ObsRequest;

/// <summary>The built-in engine's own request; a part left null isn't changed.</summary>
internal sealed record SetSceneItemExtras(string SceneName, int SceneItemId, string? SceneItemScaleFilter, JsonElement? SceneItemTikTok) : ObsRequest;
