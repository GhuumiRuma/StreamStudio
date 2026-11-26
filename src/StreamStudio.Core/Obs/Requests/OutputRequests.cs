using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs.Requests;

internal sealed record GetVersion : ObsRequest;
internal sealed record StartStream : ObsRequest;
internal sealed record StopStream : ObsRequest;
internal sealed record GetRecordStatus : ObsRequest;
internal sealed record GetReplayBufferStatus : ObsRequest;
internal sealed record GetVirtualCamStatus : ObsRequest;
internal sealed record GetStreamServiceSettings : ObsRequest;
internal sealed record GetVideoSettings : ObsRequest;
internal sealed record GetProfileList : ObsRequest;
internal sealed record SetProfileParameter(string ParameterCategory, string ParameterName, string ParameterValue) : ObsRequest;
internal sealed record EngineStartRecording(string Path, IReadOnlyList<string> VoiceSources) : ObsRequest;
internal sealed record EnginePauseRecording(bool Paused) : ObsRequest;
internal sealed record EngineStopRecording : ObsRequest;

/// <param name="StreamServiceSettings">Sent even when null (a restored backup can hold null).</param>
internal sealed record SetStreamServiceSettings(string StreamServiceType, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonNode? StreamServiceSettings) : ObsRequest;

internal sealed record SetVideoSettings(int OutputWidth, int OutputHeight, int FpsNumerator, int FpsDenominator) : ObsRequest
{
    public SetVideoSettings(ObsVideoSettings video) : this(video.OutputWidth, video.OutputHeight, video.FpsNumerator, video.FpsDenominator) { }
}

/// <summary>Answers whether the stream is on.</summary>
internal sealed record GetStreamStatus : ObsRequest<bool>
{
    public override bool ReadResponse(JsonElement response) => JsonRead.IsTrue(response, "outputActive");
}

/// <summary>Answers with the parameter's value, or its default when it has none.</summary>
internal sealed record GetProfileParameter(string ParameterCategory, string ParameterName) : ObsRequest<string?>
{
    public override string? ReadResponse(JsonElement response) => Read(response);

    public static string? Read(JsonElement response) => JsonRead.Text(response, "parameterValue") ?? JsonRead.Text(response, "defaultParameterValue");
}
