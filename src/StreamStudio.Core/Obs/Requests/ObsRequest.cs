using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs.Requests;

/// <summary>One request to OBS or the built-in engine: its type and what it sends.</summary>
internal interface IObsRequest
{
    string RequestType { get; }

    /// <summary>What the request sends, made afresh each time; null when it sends nothing.</summary>
    JsonObject? RequestData();
}

/// <summary>A request whose answer is read as a <typeparamref name="TResponse"/>.</summary>
internal interface IObsRequest<out TResponse> : IObsRequest
{
    TResponse ReadResponse(JsonElement response);
}

/// <summary>
/// A request whose type is the record's name and whose fields are its properties, in obs-websocket's camelCase. A
/// property that is null isn't sent.
/// </summary>
internal abstract record ObsRequest<TResponse> : IObsRequest<TResponse>
{
    private static readonly JsonSerializerOptions Fields = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    [JsonIgnore]
    public string RequestType => GetType().Name;

    public JsonObject? RequestData() => JsonSerializer.SerializeToNode(this, GetType(), Fields) is JsonObject { Count: > 0 } data ? data : null;

    public abstract TResponse ReadResponse(JsonElement response);

    public static implicit operator ObsBatchRequest(ObsRequest<TResponse> request) => new(request);
}

/// <summary>A request whose answer is used as it comes, if at all.</summary>
internal abstract record ObsRequest : ObsRequest<JsonElement>
{
    public override JsonElement ReadResponse(JsonElement response) => response;
}

/// <summary>A request that answers with the scene item it made or found.</summary>
internal abstract record ObsSceneItemRequest : ObsRequest<int?>
{
    public override int? ReadResponse(JsonElement response) => JsonRead.RoundedInt(response, "sceneItemId");
}

/// <summary>Sends a typed request through RequestAsync and reads its answer, failing as RequestAsync does.</summary>
internal static class ObsRequestExtensions
{
    public static async Task<TResponse> SendAsync<TResponse>(this IObsConnection obs, IObsRequest<TResponse> request, CancellationToken cancellationToken = default) =>
        request.ReadResponse(await obs.RequestAsync(request.RequestType, request.RequestData(), cancellationToken).ConfigureAwait(false));

    public static async Task<TResponse> SendAsync<TResponse>(this IObsTransport obs, IObsRequest<TResponse> request, CancellationToken cancellationToken = default) =>
        request.ReadResponse(await obs.RequestAsync(request.RequestType, request.RequestData(), cancellationToken).ConfigureAwait(false));
}
