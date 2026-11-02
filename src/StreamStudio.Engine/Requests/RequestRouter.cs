using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Requests;

[Flags]
internal enum RouteFlags
{
    None = 0,

    /// <summary>Changes the scene collection: success schedules a save.</summary>
    Mutates = 1,

    /// <summary>Allowed before the engine is set up (everything else gets 207 until then).</summary>
    AnyTime = 2,

    /// <summary>Left out of GetVersion's availableRequests.</summary>
    Hidden = 4,
}

/// <summary>How a request batch runs (obs-websocket's RequestBatchExecutionType).</summary>
internal static class BatchExecution
{
    public const int None = -1;
    public const int SerialRealtime = 0;
    public const int SerialFrame = 1;
    public const int Parallel = 2;
}

/// <summary>A request's result: <see cref="EngineStatus.Success"/> with optional data, or a failure code and comment.</summary>
internal readonly record struct RequestOutcome(int Code, string? Comment, JsonNode? Data)
{
    public bool Succeeded => Code == EngineStatus.Success;
}

/// <summary>
/// Finds the handler for each request type and runs it on the engine's main thread, turning failures into
/// obs-websocket status codes. Also runs obs-websocket style request batches.
/// </summary>
internal sealed class RequestRouter
{
    public const string BatchRequestType = "RequestBatch";

    private readonly Dictionary<string, Route> _routes = new(StringComparer.Ordinal);

    public RequestRouter()
    {
        AddAsync("Sleep", SleepAsync, RouteFlags.AnyTime);
    }

    /// <summary>False until the engine is set up.</summary>
    public Func<bool> IsReady { get; set; } = static () => true;

    /// <summary>Called after a request flagged <see cref="RouteFlags.Mutates"/> succeeds.</summary>
    public Action? Mutated { get; set; }

    /// <summary>How long one video frame lasts, for Sleep in frame-timed batches.</summary>
    public Func<TimeSpan> FrameInterval { get; set; } = static () => TimeSpan.FromSeconds(1.0 / 30);

    public void Add(string type, Func<RequestArgs, JsonNode?> handler, RouteFlags flags = RouteFlags.None) =>
        _routes.Add(type, new Route(args => Task.FromResult(handler(args)), flags));

    public void AddAsync(string type, Func<RequestArgs, Task<JsonNode?>> handler, RouteFlags flags = RouteFlags.None) =>
        _routes.Add(type, new Route(handler, flags));

    public bool Handles(string type) => _routes.ContainsKey(type);

    /// <summary>The request types GetVersion lists, sorted.</summary>
    public List<string> AvailableRequests() =>
    [
        .. _routes.Where(static route => (route.Value.Flags & RouteFlags.Hidden) == 0)
            .Select(static route => route.Key)
            .Order(StringComparer.Ordinal),
    ];

    public async Task<RequestOutcome> ExecuteAsync(string? type, RequestArgs args)
    {
        if (string.IsNullOrEmpty(type))
        {
            return new(EngineStatus.MissingRequestType, "Your request's `requestType` may not be empty.", null);
        }

        if (!_routes.TryGetValue(type, out var route))
        {
            return new(EngineStatus.UnknownRequestType, "Your request type is not valid.", null);
        }

        if ((route.Flags & RouteFlags.AnyTime) == 0 && !IsReady())
        {
            return new(EngineStatus.NotReady, "The video engine is still starting.", null);
        }

        try
        {
            var data = await route.Handler(args);
            if ((route.Flags & RouteFlags.Mutates) != 0)
            {
                Mutated?.Invoke();
            }

            return new(EngineStatus.Success, null, data);
        }
        catch (RequestFailure failure)
        {
            return new(failure.Code, failure.Message, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never log the request data: it can hold a stream key.
            EngineLog.Current.Error("requests", $"{type} failed.", ex);
            return new(EngineStatus.RequestProcessingFailed, $"The video engine couldn't do that ({ex.GetType().Name}).", null);
        }
    }

    /// <summary>
    /// obs-websocket's RequestBatch (op 8), with its checks. Requests always run one after another; a failed check
    /// of the batch itself fails the whole request (obs-websocket closes the connection instead).
    /// </summary>
    public async Task<JsonNode?> ExecuteBatchAsync(RequestArgs batch)
    {
        if (!batch.Contains("requests"))
        {
            throw new RequestFailure(EngineStatus.MissingRequestField, "Your payload data is missing a `requests` field.");
        }

        var requests = batch.Data.GetProperty("requests");
        if (requests.ValueKind != JsonValueKind.Array)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "Your `requests` field must be an array.");
        }

        var executionType = BatchExecution.SerialRealtime;
        if (batch.Contains("executionType"))
        {
            var value = batch.Data.GetProperty("executionType");
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var requested) || requested < 0)
            {
                throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "Your `executionType` is not a number.");
            }

            if (requested > BatchExecution.Parallel)
            {
                throw new RequestFailure(EngineStatus.InvalidRequestField, "Your `executionType` has an invalid value.");
            }

            executionType = (int)requested;
        }

        var haltOnFailure = false;
        if (batch.Contains("haltOnFailure"))
        {
            haltOnFailure = batch.Data.GetProperty("haltOnFailure").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "Your `haltOnFailure` field must be a boolean."),
            };
        }

        var results = new JsonArray();
        foreach (var request in requests.EnumerateArray())
        {
            var isObject = request.ValueKind == JsonValueKind.Object;
            var type = isObject && request.TryGetProperty("requestType", out var typeValue) && typeValue.ValueKind == JsonValueKind.String
                ? typeValue.GetString() ?? string.Empty
                : string.Empty;
            var hasData = isObject && request.TryGetProperty("requestData", out var data) && data.ValueKind == JsonValueKind.Object;
            var args = new RequestArgs(hasData ? request.GetProperty("requestData") : EngineMessages.EmptyObject, hasData, executionType);

            // Requests within a batch can't contain batches; obs-websocket has no such request type either.
            var outcome = type == BatchRequestType
                ? new RequestOutcome(EngineStatus.UnknownRequestType, "Your request type is not valid.", null)
                : await ExecuteAsync(type, args);

            var result = new JsonObject { ["requestType"] = type };
            if (isObject && request.TryGetProperty("requestId", out var id) && id.ValueKind != JsonValueKind.Null)
            {
                result["requestId"] = ToNode(id);
            }

            var status = new JsonObject
            {
                ["result"] = outcome.Succeeded,
                ["code"] = outcome.Code,
            };
            if (!string.IsNullOrEmpty(outcome.Comment))
            {
                status["comment"] = outcome.Comment;
            }

            result["requestStatus"] = status;
            if (outcome.Data is JsonObject response)
            {
                result["responseData"] = response;
            }

            results.Add((JsonNode)result);
            if (haltOnFailure && !outcome.Succeeded)
            {
                break;
            }
        }

        return new JsonObject { ["results"] = results };
    }

    internal static JsonNode? ToNode(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(element),
        JsonValueKind.Array => JsonArray.Create(element),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => JsonValue.Create(element),
    };

    private async Task<JsonNode?> SleepAsync(RequestArgs args)
    {
        switch (args.ExecutionType)
        {
            case BatchExecution.SerialRealtime:
                await Task.Delay(TimeSpan.FromMilliseconds(args.Long("sleepMillis", 0, 50000)));
                return null;
            case BatchExecution.SerialFrame:
                await Task.Delay(FrameInterval() * args.Long("sleepFrames", 0, 10000));
                return null;
            default:
                throw new RequestFailure(EngineStatus.UnsupportedRequestBatchExecutionType, string.Empty);
        }
    }

    private sealed record Route(Func<RequestArgs, Task<JsonNode?>> Handler, RouteFlags Flags);
}
