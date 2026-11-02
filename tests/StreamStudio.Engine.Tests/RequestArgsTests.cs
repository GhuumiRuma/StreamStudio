using System.Text.Json;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Tests;

public sealed class RequestArgsTests
{
    [Fact]
    public void Required_fields_read_values()
    {
        var args = Args("""
        {
          "text":"hello",
          "empty":"",
          "number":12.75,
          "bool":true,
          "object":{"x":1},
          "array":[1]
        }
        """);

        Assert.Equal("hello", args.String("text"));
        Assert.Equal(string.Empty, args.String("empty", allowEmpty: true));
        Assert.Equal(12.75, args.Number("number"));
        Assert.Equal(12, args.Long("number"));
        Assert.True(args.Bool("bool"));
        Assert.Equal(1, args.Object("object").GetProperty("x").GetInt32());
        Assert.Single(args.Array("array").EnumerateArray());
    }

    [Fact]
    public void Optional_fields_return_null_when_missing_or_null()
    {
        var args = Args("{\"present\":null}");

        Assert.Null(args.OptionalString("missing"));
        Assert.Null(args.OptionalNumber("missing"));
        Assert.Null(args.OptionalBool("missing"));
        Assert.Null(args.OptionalObject("present"));
        Assert.False(args.Contains("present"));
    }

    [Fact]
    public void Optional_fields_validate_when_present()
    {
        var args = Args("{\"text\":5}");

        var failure = Assert.Throws<RequestFailure>(() => args.OptionalString("text"));

        Assert.Equal(EngineStatus.InvalidRequestFieldType, failure.Code);
        Assert.Equal("The field value of `text` must be a string.", failure.Message);
    }

    [Theory]
    [InlineData("{}", "missing", EngineStatus.MissingRequestField, "missing the `missing` field")]
    [InlineData("null", "text", EngineStatus.MissingRequestData, "missing or invalid")]
    [InlineData("{\"text\":5}", "text", EngineStatus.InvalidRequestFieldType, "must be a string")]
    [InlineData("{\"text\":\"\"}", "text", EngineStatus.RequestFieldEmpty, "must not be empty")]
    public void String_reports_obs_websocket_failures(string json, string key, int code, string comment)
    {
        var failure = Assert.Throws<RequestFailure>(() => Args(json).String(key));

        Assert.Equal(code, failure.Code);
        Assert.Contains(comment, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"n\":\"x\"}", EngineStatus.InvalidRequestFieldType, "must be a number")]
    [InlineData("{\"n\":-1}", EngineStatus.RequestFieldOutOfRange, "below the minimum of `0.000000`")]
    [InlineData("{\"n\":11}", EngineStatus.RequestFieldOutOfRange, "above the maximum of `10.000000`")]
    public void Number_reports_type_and_range_failures(string json, int code, string comment)
    {
        var failure = Assert.Throws<RequestFailure>(() => Args(json).Number("n", 0, 10));

        Assert.Equal(code, failure.Code);
        Assert.Contains(comment, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_clamps_special_double_values_like_obs_json()
    {
        Assert.Equal(0, RequestArgs.ToInt64(double.NaN));
        Assert.Equal(long.MaxValue, RequestArgs.ToInt64(double.PositiveInfinity));
        Assert.Equal(long.MinValue, RequestArgs.ToInt64(double.NegativeInfinity));
    }

    [Theory]
    [InlineData("{\"b\":1}", "must be boolean")]
    [InlineData("{\"b\":\"true\"}", "must be boolean")]
    public void Bool_rejects_non_boolean_fields(string json, string comment)
    {
        var failure = Assert.Throws<RequestFailure>(() => Args(json).Bool("b"));

        Assert.Equal(EngineStatus.InvalidRequestFieldType, failure.Code);
        Assert.Contains(comment, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"o\":[]}", "object")]
    [InlineData("{\"o\":{}}", "empty")]
    public void Object_rejects_wrong_type_or_empty(string json, string comment)
    {
        var failure = Assert.Throws<RequestFailure>(() => Args(json).Object("o"));

        Assert.Contains(comment, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"a\":{}}", "array")]
    [InlineData("{\"a\":[]}", "empty")]
    public void Array_rejects_wrong_type_or_empty(string json, string comment)
    {
        var failure = Assert.Throws<RequestFailure>(() => Args(json).Array("a"));

        Assert.Contains(comment, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryString_returns_false_instead_of_throwing()
    {
        var args = Args("{\"ok\":\"value\",\"empty\":\"\",\"bad\":1}");

        Assert.True(args.TryString("ok", out var value));
        Assert.Equal("value", value);
        Assert.False(args.TryString("missing", out _));
        Assert.False(args.TryString("bad", out _));
        Assert.False(args.TryString("empty", out _));
        Assert.True(args.TryString("empty", out var empty, allowEmpty: true));
        Assert.Equal(string.Empty, empty);
    }

    [Theory]
    [InlineData(double.PositiveInfinity, "inf")]
    [InlineData(double.NegativeInfinity, "-inf")]
    [InlineData(1.25, "1.250000")]
    public void FormatLimit_matches_obs_style(double value, string expected) =>
        Assert.Equal(expected, RequestArgs.FormatLimit(value));

    private static RequestArgs Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new RequestArgs(document.RootElement.Clone(), document.RootElement.ValueKind == JsonValueKind.Object);
    }
}
