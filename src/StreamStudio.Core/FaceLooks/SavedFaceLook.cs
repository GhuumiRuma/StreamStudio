using System.Text.Json;
using System.Text.Json.Serialization;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.FaceLooks;

/// <summary>Everything in face-looks.json.</summary>
public sealed record FaceLookLibraryState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public IReadOnlyList<SavedFaceLook> Looks { get; init; } = [];
}

/// <summary>One of "My looks": a makeup and touch-up look saved by name, to be put on any camera.</summary>
public sealed record SavedFaceLook : INamedItem
{
    public string Id { get; init; } = StudioIds.New();
    public string Name { get; init; } = "";
    public DateTimeOffset SavedAt { get; init; }

    /// <summary>
    /// The look as its JSON object (the same file ReelForge's editor reads), kept as the object itself in face-looks.json
    /// so a look can be copied out as it is.
    /// </summary>
    [JsonPropertyName("look")]
    [JsonConverter(typeof(RawJsonTextConverter))]
    public string LookJson { get; init; } = "";

    /// <summary>The look, named like this entry. Every call gives a fresh copy to change.</summary>
    public FaceLook ToLook()
    {
        var look = FaceLook.ParseOrDefault(LookJson);
        look.Name = Name;
        return look;
    }
}

/// <summary>Holds a JSON object as its text in memory, and writes it as the object itself rather than as an escaped string.</summary>
internal sealed class RawJsonTextConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return document.RootElement.GetRawText();
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteRawValue(value);
    }
}
