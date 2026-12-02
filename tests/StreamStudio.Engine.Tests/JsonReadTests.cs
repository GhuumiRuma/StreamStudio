using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Engine.Tests;

public sealed class JsonReadTests
{
    [Theory]
    [InlineData("""{"f":"Hi"}""", "Hi", "Hi", "Hi", "Hi", "Hi")]
    [InlineData("""{"f":"  "}""", "  ", "  ", null, "  ", "  ")]
    [InlineData("""{"f":null}""", null, "", null, null, "")]
    [InlineData("""{"f":12.50}""", null, "", null, "12.50", "12.50")]
    [InlineData("""{"f":true}""", null, "", null, "true", "True")]
    [InlineData("""{"f":{"a":1}}""", null, "", null, """{"a":1}""", """{"a":1}""")]
    [InlineData("""{}""", null, "", null, null, null)]
    [InlineData("""["f"]""", null, "", null, null, null)]
    public void Each_text_reader_says_what_it_gives_back_for_anything_but_a_string(string json, string? text, string orEmpty, string? nonBlank, string? asText, string? asString)
    {
        var element = Parse(json);

        Assert.Equal(
            (text, orEmpty, nonBlank, asText, asString),
            (JsonRead.String(element, "f"), JsonRead.StringOrEmpty(element, "f"), JsonRead.NonBlankString(element, "f"), JsonRead.Text(element, "f"), JsonRead.AsString(element, "f")));
    }

    [Theory]
    [InlineData("""{"f":true}""", true, true)]
    [InlineData("""{"f":false}""", false, false)]
    [InlineData("""{"f":"true"}""", false, null)]
    [InlineData("""{"f":1}""", false, null)]
    [InlineData("""{}""", false, null)]
    [InlineData("""[true]""", false, null)]
    public void True_or_false_is_only_a_JSON_boolean(string json, bool isTrue, bool? flag)
    {
        var element = Parse(json);

        Assert.Equal((isTrue, flag), (JsonRead.IsTrue(element, "f"), JsonRead.Bool(element, "f")));
    }

    [Theory]
    [InlineData("""{"f":7}""", 7, 7, 7L, 7d)]
    [InlineData("""{"f":7.0}""", null, 7, null, 7d)]
    [InlineData("""{"f":2.5}""", null, 2, null, 2.5)]
    [InlineData("""{"f":3.5}""", null, 4, null, 3.5)]
    [InlineData("""{"f":4294967296}""", null, int.MaxValue, 4294967296L, 4294967296d)]
    [InlineData("""{"f":"7"}""", null, null, null, null)]
    [InlineData("""{"f":null}""", null, null, null, null)]
    [InlineData("""{}""", null, null, null, null)]
    public void Numbers_are_whole_rounded_or_as_they_are(string json, int? whole, int? rounded, long? wholeLong, double? number)
    {
        var element = Parse(json);

        Assert.Equal(
            (whole, rounded, wholeLong, number),
            (JsonRead.Int(element, "f"), JsonRead.RoundedInt(element, "f"), JsonRead.Long(element, "f"), JsonRead.Double(element, "f")));
    }

    [Theory]
    [InlineData("""{"f":"Hi"}""", "Hi", null, null, null, null)]
    [InlineData("""{"f":false}""", null, false, null, null, null)]
    [InlineData("""{"f":7}""", null, null, 7, 7L, 7d)]
    [InlineData("""{"f":7.5}""", null, null, null, null, 7.5)]
    [InlineData("""{"f":4294967296}""", null, null, null, 4294967296L, 4294967296d)]
    [InlineData("""{"f":null}""", null, null, null, null, null)]
    [InlineData("""{"f":[1]}""", null, null, null, null, null)]
    [InlineData("""{}""", null, null, null, null, null)]
    public void A_parsed_object_reads_the_same_kinds_of_values(string json, string? text, bool? flag, int? whole, long? wholeLong, double? number)
    {
        var obj = JsonNode.Parse(json)!.AsObject();

        Assert.Equal(
            (text, flag, whole, wholeLong, number),
            (JsonRead.String(obj, "f"), JsonRead.Bool(obj, "f"), JsonRead.Int(obj, "f"), JsonRead.Long(obj, "f"), JsonRead.Double(obj, "f")));
        Assert.Null(JsonRead.String((JsonObject?)null, "f"));
    }

    [Theory]
    [InlineData("7", 7L, 7)]
    [InlineData("7.0", 7L, 7)]
    [InlineData("-0.0", 0L, 0)]
    [InlineData("1e3", 1000L, 1000)]
    [InlineData("2147483648.0", 2147483648L, null)]
    [InlineData("4294967296", 4294967296L, null)]
    [InlineData("4294967296.0", 4294967296L, null)]
    [InlineData("9223372036854775807", long.MaxValue, null)]
    [InlineData("7.5", null, null)]
    [InlineData("1e19", null, null)]
    [InlineData("\"7\"", null, null)]
    [InlineData("true", null, null)]
    [InlineData("null", null, null)]
    public void Whole_numbers_count_even_written_with_a_point(string value, long? wholeLong, int? wholeInt)
    {
        var obj = JsonNode.Parse($$"""{"f":{{value}}}""")!.AsObject();

        Assert.Equal((wholeLong, wholeInt), (JsonRead.WholeLong(obj, "f"), JsonRead.WholeInt(obj, "f")));
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
