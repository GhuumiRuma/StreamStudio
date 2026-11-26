using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs.Requests;

internal sealed record GetInputList : ObsRequest;
internal sealed record GetInputKindList(bool Unversioned) : ObsRequest;
internal sealed record GetSpecialInputs : ObsRequest;
internal sealed record CreateInput(string SceneName, string InputName, string InputKind, JsonNode InputSettings, bool SceneItemEnabled) : ObsSceneItemRequest;
internal sealed record RemoveInput(string InputName) : ObsRequest;
internal sealed record SetInputName(string InputName, string NewInputName) : ObsRequest;
internal sealed record GetInputSettings(string InputName) : ObsRequest;
internal sealed record SetInputSettings(string InputName, JsonObject InputSettings, bool Overlay) : ObsRequest;
internal sealed record GetInputDefaultSettings(string InputKind) : ObsRequest;
internal sealed record GetInputPropertiesListPropertyItems(string InputName, string PropertyName) : ObsRequest;
internal sealed record OpenInputPropertiesDialog(string InputName) : ObsRequest;
internal sealed record GetSourceScreenshot(string SourceName, string ImageFormat, int ImageWidth, int? ImageCompressionQuality) : ObsRequest;

internal sealed record GetInputVolume(string InputName) : ObsRequest;
internal sealed record GetInputMute(string InputName) : ObsRequest;
internal sealed record SetInputMute(string InputName, bool InputMuted) : ObsRequest;
internal sealed record ToggleInputMute(string InputName) : ObsRequest;
internal sealed record GetInputAudioMonitorType(string InputName) : ObsRequest;
internal sealed record SetInputAudioMonitorType(string InputName, string MonitorType) : ObsRequest;
internal sealed record GetInputAudioSyncOffset(string InputName) : ObsRequest;

/// <summary>Sets one of the two: a multiplier (0 is silent) or decibels.</summary>
internal sealed record SetInputVolume(string InputName, double? InputVolumeMul = null, double? InputVolumeDb = null) : ObsRequest;

// The built-in engine's own requests, for its properties panel.
internal sealed record GetSourcePropertiesForm(string SourceName, string? FilterName) : ObsRequest;
internal sealed record PressInputPropertiesButton(string SourceName, string PropertyName) : ObsRequest;
