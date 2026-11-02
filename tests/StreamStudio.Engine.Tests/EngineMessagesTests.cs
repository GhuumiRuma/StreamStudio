using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Engine.Tests;

public sealed class EngineMessagesTests
{
    [Fact]
    public void Request_round_trips_with_object_data()
    {
        var message = EngineMessages.Parse(EngineMessages.Request(42, "GetVersion", new JsonObject { ["x"] = 3 }));

        Assert.Equal(EngineMessageKind.Request, message.Kind);
        Assert.Equal(42, message.Id);
        Assert.Equal("GetVersion", message.Type);
        Assert.True(message.Ok);
        Assert.Equal(3, message.Data.GetProperty("x").GetInt32());
    }

    [Fact]
    public void Response_round_trips_with_empty_data_when_null()
    {
        var message = EngineMessages.Parse(EngineMessages.Response(9, null));

        Assert.Equal(EngineMessageKind.Response, message.Kind);
        Assert.Equal(9, message.Id);
        Assert.Equal(EngineStatus.Success, message.Code);
        Assert.Equal(JsonValueKind.Object, message.Data.ValueKind);
        Assert.Empty(message.Data.EnumerateObject());
    }

    [Fact]
    public void Error_round_trips_status_code_and_comment()
    {
        var message = EngineMessages.Parse(EngineMessages.Error(7, EngineStatus.ResourceNotFound, "gone"));

        Assert.False(message.Ok);
        Assert.Equal(EngineStatus.ResourceNotFound, message.Code);
        Assert.Equal("gone", message.Error);
    }

    [Fact]
    public void Event_round_trips_type_and_data()
    {
        var message = EngineMessages.Parse(EngineMessages.Event("SceneCreated", new JsonObject { ["sceneName"] = "A" }));

        Assert.Equal(EngineMessageKind.Event, message.Kind);
        Assert.Equal("SceneCreated", message.Type);
        Assert.Equal("A", message.Data.GetProperty("sceneName").GetString());
    }

    [Theory]
    [InlineData("not json", "valid JSON")]
    [InlineData("[]", "op")]
    [InlineData("{}", "op")]
    [InlineData("{\"op\":\"bad\"}", "unknown")]
    [InlineData("{\"op\":\"req\",\"type\":\"X\"}", "id")]
    [InlineData("{\"op\":\"req\",\"id\":1}", "type")]
    [InlineData("{\"op\":\"evt\",\"type\":\"\"}", "type")]
    public void Parse_rejects_malformed_messages(string json, string text)
    {
        var ex = Assert.Throws<InvalidDataException>(() => EngineMessages.Parse(Encoding.UTF8.GetBytes(json)));

        Assert.Contains(text, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_defaults_error_responses_without_code_to_generic_error()
    {
        var message = EngineMessages.Parse("{\"op\":\"res\",\"id\":5,\"ok\":false}"u8);

        Assert.False(message.Ok);
        Assert.Equal(EngineStatus.GenericError, message.Code);
    }
}
