using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Tests;

public sealed class RequestRouterAndNamesTests
{
    [Fact]
    public async Task ExecuteAsync_runs_registered_handler_and_marks_mutation()
    {
        var mutated = false;
        var router = new RequestRouter { Mutated = () => mutated = true };
        router.Add("Set", args => new JsonObject { ["value"] = args.String("value") }, RouteFlags.Mutates);

        var outcome = await router.ExecuteAsync("Set", Args("{\"value\":\"ok\"}"));

        Assert.True(outcome.Succeeded);
        Assert.True(mutated);
        Assert.Equal("ok", outcome.Data!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_returns_status_for_unknown_missing_not_ready_and_failures()
    {
        var router = new RequestRouter { IsReady = () => false };
        router.Add("ReadyOnly", _ => null);
        router.Add("AnyTime", _ => throw new RequestFailure(EngineStatus.ResourceNotFound, "gone"), RouteFlags.AnyTime);
        router.Add("Throws", _ => throw new InvalidOperationException("boom"), RouteFlags.AnyTime);

        Assert.Equal(EngineStatus.MissingRequestType, (await router.ExecuteAsync(null, RequestArgs.Empty)).Code);
        Assert.Equal(EngineStatus.UnknownRequestType, (await router.ExecuteAsync("Missing", RequestArgs.Empty)).Code);
        Assert.Equal(EngineStatus.NotReady, (await router.ExecuteAsync("ReadyOnly", RequestArgs.Empty)).Code);
        var failure = await router.ExecuteAsync("AnyTime", RequestArgs.Empty);
        Assert.Equal(EngineStatus.ResourceNotFound, failure.Code);
        Assert.Equal("gone", failure.Comment);
        var thrown = await router.ExecuteAsync("Throws", RequestArgs.Empty);
        Assert.Equal(EngineStatus.RequestProcessingFailed, thrown.Code);
        Assert.Contains("InvalidOperationException", thrown.Comment, StringComparison.Ordinal);
    }

    [Fact]
    public void AvailableRequests_are_sorted_and_hide_hidden_routes()
    {
        var router = new RequestRouter();
        router.Add("Zulu", _ => null);
        router.Add("Alpha", _ => null);
        router.Add("Hidden", _ => null, RouteFlags.Hidden);

        Assert.Equal(["Alpha", "Sleep", "Zulu"], router.AvailableRequests());
    }

    [Fact]
    public async Task ExecuteBatchAsync_runs_serial_requests_and_halts_on_failure()
    {
        var router = new RequestRouter();
        router.Add("Echo", args => new JsonObject { ["value"] = args.String("value") });
        router.Add("Fail", _ => throw new RequestFailure(EngineStatus.ResourceNotFound, "gone"));
        var batch = Args("""
        {
          "haltOnFailure": true,
          "requests": [
            { "requestType": "Echo", "requestId": "a", "requestData": { "value": "one" } },
            { "requestType": "Fail", "requestId": "b" },
            { "requestType": "Echo", "requestId": "c", "requestData": { "value": "two" } }
          ]
        }
        """);

        var result = (JsonObject)(await router.ExecuteBatchAsync(batch))!;
        var results = result["results"]!.AsArray();

        Assert.Equal(2, results.Count);
        Assert.True(results[0]!["requestStatus"]!["result"]!.GetValue<bool>());
        Assert.Equal("one", results[0]!["responseData"]!["value"]!.GetValue<string>());
        Assert.False(results[1]!["requestStatus"]!["result"]!.GetValue<bool>());
        Assert.Equal(EngineStatus.ResourceNotFound, results[1]!["requestStatus"]!["code"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("{}", EngineStatus.MissingRequestField, "requests")]
    [InlineData("{\"requests\":{}}", EngineStatus.InvalidRequestFieldType, "array")]
    [InlineData("{\"requests\":[],\"executionType\":\"x\"}", EngineStatus.InvalidRequestFieldType, "number")]
    [InlineData("{\"requests\":[],\"executionType\":3}", EngineStatus.InvalidRequestField, "invalid")]
    [InlineData("{\"requests\":[],\"haltOnFailure\":1}", EngineStatus.InvalidRequestFieldType, "boolean")]
    public async Task ExecuteBatchAsync_validates_batch_shape(string json, int code, string comment)
    {
        var failure = await Assert.ThrowsAsync<RequestFailure>(() => new RequestRouter().ExecuteBatchAsync(Args(json)));

        Assert.Equal(code, failure.Code);
        Assert.Contains(comment, failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sleep_supports_realtime_and_frame_batches_but_not_parallel_or_direct()
    {
        var router = new RequestRouter { FrameInterval = () => TimeSpan.Zero };
        var realtime = await router.ExecuteBatchAsync(Args("{\"requests\":[{\"requestType\":\"Sleep\",\"requestData\":{\"sleepMillis\":0}}]}"));
        var frame = await router.ExecuteBatchAsync(Args("{\"executionType\":1,\"requests\":[{\"requestType\":\"Sleep\",\"requestData\":{\"sleepFrames\":0}}]}"));
        var parallel = await router.ExecuteBatchAsync(Args("{\"executionType\":2,\"requests\":[{\"requestType\":\"Sleep\",\"requestData\":{}}]}"));
        var direct = await router.ExecuteAsync("Sleep", RequestArgs.Empty);

        Assert.NotNull(realtime);
        Assert.NotNull(frame);
        Assert.Equal(EngineStatus.UnsupportedRequestBatchExecutionType, parallel!["results"]![0]!["requestStatus"]!["code"]!.GetValue<int>());
        Assert.Equal(EngineStatus.UnsupportedRequestBatchExecutionType, direct.Code);
    }

    [Fact]
    public void ToNode_preserves_json_value_kinds()
    {
        using var document = JsonDocument.Parse("{\"s\":\"text\",\"n\":3,\"b\":true,\"a\":[1],\"o\":{\"x\":1},\"z\":null}");
        var root = document.RootElement;

        Assert.Equal("text", RequestRouter.ToNode(root.GetProperty("s"))!.GetValue<string>());
        Assert.Equal(3, RequestRouter.ToNode(root.GetProperty("n"))!.GetValue<int>());
        Assert.True(RequestRouter.ToNode(root.GetProperty("b"))!.GetValue<bool>());
        Assert.IsType<JsonArray>(RequestRouter.ToNode(root.GetProperty("a")));
        Assert.IsType<JsonObject>(RequestRouter.ToNode(root.GetProperty("o")));
        Assert.Null(RequestRouter.ToNode(root.GetProperty("z")));
    }

    [Theory]
    [InlineData(0, "OBS_MONITORING_TYPE_NONE")]
    [InlineData(1, "OBS_MONITORING_TYPE_MONITOR_ONLY")]
    [InlineData(2, "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT")]
    public void Monitoring_names_round_trip(int raw, string name)
    {
        var value = (ObsMonitoringType)raw;
        Assert.Equal(name, ObsNames.Monitoring(value));
        Assert.True(ObsNames.TryParseMonitoring(name, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Theory]
    [InlineData(0, "OBS_BOUNDS_NONE")]
    [InlineData(1, "OBS_BOUNDS_STRETCH")]
    [InlineData(6, "OBS_BOUNDS_MAX_ONLY")]
    public void Bounds_names_round_trip(int raw, string name)
    {
        var value = (ObsBoundsType)raw;
        Assert.Equal(name, ObsNames.Bounds(value));
        Assert.True(ObsNames.TryParseBounds(name, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Fact]
    public void Names_default_unknown_values_to_first_name_and_unknown_text_fails_parse()
    {
        Assert.Equal("OBS_SOURCE_TYPE_INPUT", ObsNames.SourceType((ObsSourceType)999));
        Assert.Equal("OBS_BLEND_NORMAL", ObsNames.Blending((ObsBlendingType)999));
        Assert.False(ObsNames.TryParseMonitoring("nope", out var monitoring));
        Assert.Equal(ObsMonitoringType.None, monitoring);
        Assert.False(ObsNames.TryParseBounds("nope", out var bounds));
        Assert.Equal(ObsBoundsType.None, bounds);
    }

    [Theory]
    [InlineData(1f, 0f)]
    [InlineData(0f, float.NegativeInfinity)]
    [InlineData(0.5f, -6.0206003f)]
    public void MulToDb_matches_obs_math(float mul, float expected) =>
        Assert.Equal(expected, ObsNames.MulToDb(mul), 5);

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(float.NegativeInfinity, 0f)]
    [InlineData(-6.0206003f, 0.5f)]
    public void DbToMul_matches_obs_math(float db, float expected) =>
        Assert.Equal(expected, ObsNames.DbToMul(db), 5);

    [Fact]
    public void DbForJson_and_Timecode_match_obs_websocket_format()
    {
        Assert.Equal(-100.0, ObsNames.DbForJson(double.NegativeInfinity));
        Assert.Equal(-12.5, ObsNames.DbForJson(-12.5));
        Assert.Equal("00:01:02.345", ObsNames.Timecode(62_345));
        Assert.Equal("25:01:01.007", ObsNames.Timecode(90_061_007));
    }

    private static RequestArgs Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new RequestArgs(document.RootElement.Clone(), document.RootElement.ValueKind == JsonValueKind.Object);
    }
}


