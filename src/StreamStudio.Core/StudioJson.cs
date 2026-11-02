using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamStudio.Core;

/// <summary>Shared JSON settings: camelCase names and enums as camelCase strings, for files and the overlay wire format alike.</summary>
public static class StudioJson
{
    public static JsonSerializerOptions File { get; } = Create(indented: true);

    public static JsonSerializerOptions Wire { get; } = Create(indented: false);

    public static T DeepClone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, Wire), Wire)!;

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
