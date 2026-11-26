using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs.Requests;

internal sealed record GetSourceFilterKindList : ObsRequest;
internal sealed record GetSourceFilterDefaultSettings(string FilterKind) : ObsRequest;
internal sealed record RemoveSourceFilter(string SourceName, string FilterName) : ObsRequest;
internal sealed record SetSourceFilterEnabled(string SourceName, string FilterName, bool FilterEnabled) : ObsRequest;
internal sealed record SetSourceFilterIndex(string SourceName, string FilterName, int FilterIndex) : ObsRequest;
internal sealed record SetSourceFilterSettings(string SourceName, string FilterName, JsonObject FilterSettings, bool Overlay) : ObsRequest;
internal sealed record PressSourceFilterPropertiesButton(string SourceName, string PropertyName, string? FilterName) : ObsRequest;

/// <summary>Her OBS ignores the place and on/off; the built-in engine takes them.</summary>
internal sealed record CreateSourceFilter(string SourceName, string FilterName, string FilterKind, JsonNode FilterSettings, int? FilterIndex = null, bool? FilterEnabled = null) : ObsRequest;

/// <summary>Answers with the source's filters, in their order.</summary>
internal sealed record GetSourceFilterList(string SourceName) : ObsRequest<IReadOnlyList<ObsSourceFilterInfo>>
{
    public override IReadOnlyList<ObsSourceFilterInfo> ReadResponse(JsonElement response) => Read(response);

    public static IReadOnlyList<ObsSourceFilterInfo> Read(JsonElement response) =>
        response.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Array
            ? filters.EnumerateArray().Select(ObsSourceFilterInfo.FromJson).OrderBy(f => f.Index).ToArray()
            : [];
}
