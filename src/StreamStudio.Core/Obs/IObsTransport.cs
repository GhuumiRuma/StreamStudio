using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs;

/// <summary>
/// What <see cref="ObsController"/> talks through: obs-websocket to the owner's own OBS, or the private pipe to
/// Stream Studio's built-in engine (which answers the same requests and raises the same events).
/// </summary>
internal interface IObsTransport : IAsyncDisposable
{
    /// <summary>The event categories currently asked for (<see cref="ObsEventSubscriptions"/>).</summary>
    int EventSubscriptions { get; }

    /// <summary>True once the connection has ended; set before <see cref="Disconnected"/> is raised.</summary>
    bool IsClosed { get; }

    /// <summary>True for the built-in engine, false for the owner's own OBS.</summary>
    bool IsBuiltInEngine { get; }

    /// <summary>
    /// True when OBS runs on another computer. Then the connection crosses her home network without a secure
    /// connection, so a request whose answer includes her stream key is never sent (it fails without reaching OBS).
    /// </summary>
    bool IsOnAnotherComputer { get; }

    event EventHandler<ObsEvent>? EventReceived;

    event EventHandler? Disconnected;

    /// <exception cref="ObsRequestException">The request failed.</exception>
    /// <exception cref="TimeoutException">No answer in time.</exception>
    /// <exception cref="IOException">The connection went away (a WebSocketException for OBS).</exception>
    Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default);

    /// <summary>Several requests in one message; one result per request, in order. Failures don't throw.</summary>
    Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default);
    /// <summary>
    /// A batch that runs inside one video frame (obs-websocket SerialFrame), so no frame is drawn halfway. Transports that
    /// can't say so run it as an ordinary batch.
    /// </summary>
    Task<IReadOnlyList<ObsBatchResult>> RequestBatchInOneFrameAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        RequestBatchAsync(requests, haltOnFailure, cancellationToken);

    /// <summary>Changes which events are sent.</summary>
    Task ReidentifyAsync(int eventSubscriptions, CancellationToken cancellationToken = default);
}

/// <summary>obs-websocket's RequestBatch shapes, shared by both transports.</summary>
internal static class ObsBatch
{
    /// <summary>The <c>requests</c> array; each request's id is its index.</summary>
    public static JsonArray BuildRequests(IReadOnlyList<ObsBatchRequest> requests)
    {
        var array = new JsonArray();
        for (var i = 0; i < requests.Count; i++)
        {
            array.Add((JsonNode)new JsonObject
            {
                ["requestType"] = requests[i].RequestType,
                ["requestId"] = i.ToString(CultureInfo.InvariantCulture),
                ["requestData"] = requests[i].RequestData?.DeepClone() ?? new JsonObject(),
            });
        }

        return array;
    }

    /// <summary>Matches the answer's <c>results</c> to the requests; ones missing from it fail with <paramref name="skippedComment"/>.</summary>
    public static IReadOnlyList<ObsBatchResult> ParseResults(IReadOnlyList<ObsBatchRequest> requests, JsonElement response, string skippedComment)
    {
        var results = new ObsBatchResult[requests.Count];
        if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("results", out var resultArray) && resultArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var result in resultArray.EnumerateArray())
            {
                if (result.ValueKind != JsonValueKind.Object
                    || !result.TryGetProperty("requestId", out var rid)
                    || rid.ValueKind != JsonValueKind.String
                    || !int.TryParse(rid.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
                    || index < 0
                    || index >= results.Length)
                {
                    continue;
                }

                var hasStatus = result.TryGetProperty("requestStatus", out var status) && status.ValueKind == JsonValueKind.Object;
                var ok = hasStatus && status.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.True;
                var code = hasStatus && status.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var parsed) ? parsed : 0;
                var comment = hasStatus && status.TryGetProperty("comment", out var cm) && cm.ValueKind == JsonValueKind.String ? cm.GetString() : null;
                var data = result.TryGetProperty("responseData", out var rd) && rd.ValueKind == JsonValueKind.Object ? rd.Clone() : EmptyObject();
                results[index] = new ObsBatchResult(requests[index].RequestType, ok, code, comment, data);
            }
        }

        for (var i = 0; i < results.Length; i++)
        {
            results[i] ??= new ObsBatchResult(requests[i].RequestType, false, 0, skippedComment, EmptyObject());
        }

        return results;
    }

    public static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
