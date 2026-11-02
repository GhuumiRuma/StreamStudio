using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsBatchTests
{
    private const string Skipped = "Skipped.";

    [Fact]
    public void BuildRequestsNumbersThemInOrder()
    {
        var data = new JsonObject { ["sceneName"] = "Just Chatting" };
        var array = ObsBatch.BuildRequests(
        [
            new ObsBatchRequest("GetVersion"),
            new ObsBatchRequest("SetCurrentProgramScene", data),
            new ObsBatchRequest("GetSceneList"),
        ]);

        Assert.Equal(3, array.Count);
        Assert.Equal(["0", "1", "2"], array.Select(r => r!["requestId"]!.GetValue<string>()));
        Assert.Equal(["GetVersion", "SetCurrentProgramScene", "GetSceneList"], array.Select(r => r!["requestType"]!.GetValue<string>()));
        Assert.Equal("{}", array[0]!["requestData"]!.ToJsonString());
        Assert.Equal("{}", array[2]!["requestData"]!.ToJsonString());
    }

    [Fact]
    public void BuildRequestsCopiesTheDataSoTheCallerKeepsIt()
    {
        var data = new JsonObject { ["sceneName"] = "Just Chatting", ["nested"] = new JsonObject { ["x"] = 1 } };
        var array = ObsBatch.BuildRequests([new ObsBatchRequest("SetCurrentProgramScene", data)]);

        var sent = array[0]!["requestData"]!;
        Assert.NotSame(data, sent);
        Assert.Null(data.Parent);
        Assert.Equal(data.ToJsonString(), sent.ToJsonString());

        sent["sceneName"] = "Changed";
        Assert.Equal("Just Chatting", data["sceneName"]!.GetValue<string>());
    }

    [Fact]
    public void ParseResultsMatchesAnswersById()
    {
        var requests = Requests("GetVersion", "GetSceneList");
        var results = Parse(requests, """
            {
              "results": [
                { "requestType": "Whatever", "requestId": "1", "requestStatus": { "result": false, "code": 600, "comment": "No such scene." } },
                { "requestType": "Whatever", "requestId": "0", "requestStatus": { "result": true, "code": 100 }, "responseData": { "obsVersion": "32.2.2" } }
              ]
            }
            """);

        Assert.Equal("GetVersion", results[0].RequestType);
        Assert.True(results[0].Success);
        Assert.Equal(100, results[0].Code);
        Assert.Null(results[0].Comment);
        Assert.Equal("32.2.2", results[0].ResponseData.GetProperty("obsVersion").GetString());

        Assert.Equal("GetSceneList", results[1].RequestType);
        Assert.False(results[1].Success);
        Assert.Equal(600, results[1].Code);
        Assert.Equal("No such scene.", results[1].Comment);
        Assert.Equal("{}", results[1].ResponseData.GetRawText());
    }

    [Theory]
    [InlineData("""{ "requestStatus": { "result": true, "code": 100 } }""")]
    [InlineData("""{ "requestId": 0, "requestStatus": { "result": true, "code": 100 } }""")]
    [InlineData("""{ "requestId": "x", "requestStatus": { "result": true, "code": 100 } }""")]
    [InlineData("""{ "requestId": "-1", "requestStatus": { "result": true, "code": 100 } }""")]
    [InlineData("""{ "requestId": "3", "requestStatus": { "result": true, "code": 100 } }""")]
    [InlineData("\"0\"")]
    public void AnswersThatDontMatchARequestLeaveItSkipped(string result)
    {
        var results = Parse(Requests("GetVersion", "GetStats", "GetSceneList"), $$"""{ "results": [ {{result}} ] }""");

        Assert.All(results, AssertSkipped);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "results": "none" }""")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{ "results": [] }""")]
    public void AnAnswerWithoutResultsSkipsEverything(string response)
    {
        var results = Parse(Requests("GetVersion", "GetStats"), response);

        Assert.Equal(["GetVersion", "GetStats"], results.Select(r => r.RequestType));
        Assert.All(results, AssertSkipped);
    }

    [Fact]
    public void OddStatusesAreReadLeniently()
    {
        var results = Parse(Requests("A", "B", "C", "D", "E", "F"), """
            {
              "results": [
                { "requestId": "0", "requestStatus": { "result": "true", "code": "100", "comment": 42 }, "responseData": [1, 2] },
                { "requestId": "1", "requestStatus": { "result": true, "code": 100.5 }, "responseData": null },
                { "requestId": "2", "requestStatus": { "result": false, "code": 99999999999, "comment": "Too big." } },
                { "requestId": "3", "responseData": { "kept": true } },
                { "requestId": "4", "requestStatus": "ok", "responseData": { "kept": 1 } },
                { "requestId": "5", "requestStatus": { "result": true, "code": 100 }, "responseData": "text" }
              ]
            }
            """);

        Assert.False(results[0].Success);
        Assert.Equal(0, results[0].Code);
        Assert.Null(results[0].Comment);
        Assert.Equal("{}", results[0].ResponseData.GetRawText());

        Assert.True(results[1].Success);
        Assert.Equal(0, results[1].Code);
        Assert.Equal("{}", results[1].ResponseData.GetRawText());

        Assert.False(results[2].Success);
        Assert.Equal(0, results[2].Code);
        Assert.Equal("Too big.", results[2].Comment);

        Assert.False(results[3].Success);
        Assert.Equal(0, results[3].Code);
        Assert.Null(results[3].Comment);
        Assert.True(results[3].ResponseData.GetProperty("kept").GetBoolean());

        Assert.False(results[4].Success);
        Assert.Null(results[4].Comment);
        Assert.Equal(1, results[4].ResponseData.GetProperty("kept").GetInt32());

        Assert.True(results[5].Success);
        Assert.Equal("{}", results[5].ResponseData.GetRawText());
    }

    [Fact]
    public void ResultsOutliveTheAnswerTheyCameFrom()
    {
        IReadOnlyList<ObsBatchResult> results;
        using (var document = JsonDocument.Parse("""{ "results": [ { "requestId": "0", "requestStatus": { "result": true, "code": 100 }, "responseData": { "scenes": ["A"] } } ] }"""))
        {
            results = ObsBatch.ParseResults(Requests("GetSceneList", "GetVersion"), document.RootElement, Skipped);
        }

        Assert.Equal("A", results[0].ResponseData.GetProperty("scenes")[0].GetString());
        Assert.Equal("{}", results[1].ResponseData.GetRawText());
    }

    private static void AssertSkipped(ObsBatchResult result)
    {
        Assert.False(result.Success);
        Assert.Equal(0, result.Code);
        Assert.Equal(Skipped, result.Comment);
        Assert.Equal("{}", result.ResponseData.GetRawText());
    }

    private static IReadOnlyList<ObsBatchRequest> Requests(params string[] types) => [.. types.Select(t => new ObsBatchRequest(t))];

    private static IReadOnlyList<ObsBatchResult> Parse(IReadOnlyList<ObsBatchRequest> requests, string json)
    {
        using var document = JsonDocument.Parse(json);
        return ObsBatch.ParseResults(requests, document.RootElement, Skipped);
    }
}
