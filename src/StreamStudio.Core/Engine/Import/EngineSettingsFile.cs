using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Engine.Import;

/// <summary>
/// Writes the picture and quality into the built-in engine's settings file (engine\engine-settings.json), in the
/// format the engine reads, keeping everything else in it (headphones, Studio Mode). Only used while the engine is
/// stopped.
/// </summary>
internal static class EngineSettingsFile
{
    private const int FormatVersion = 1;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The engine's canvas size when its settings file has no picture (the engine's own default).</summary>
    public static (int Width, int Height) DefaultCanvas { get; } = (1920, 1080);

    /// <summary>
    /// The canvas size the engine draws at: the settings file's picture when it's complete and valid (the same rule the
    /// engine reads it by), else <see cref="DefaultCanvas"/>.
    /// </summary>
    public static (int Width, int Height) ReadCanvas(string path)
    {
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root && root["video"] is JsonObject video &&
                Whole(video, "baseWidth") is int baseWidth && Whole(video, "baseHeight") is int baseHeight &&
                Whole(video, "outputWidth") is int outputWidth && Whole(video, "outputHeight") is int outputHeight &&
                Whole(video, "fpsNumerator") is >= 1 && Whole(video, "fpsDenominator") is >= 1 &&
                baseWidth is >= 8 and <= 4096 && baseHeight is >= 8 and <= 4096 &&
                outputWidth is >= 8 and <= 4096 && outputHeight is >= 8 and <= 4096)
            {
                return (baseWidth, baseHeight);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return DefaultCanvas;
    }

    private static int? Whole(JsonObject values, string name) =>
        values[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number &&
        value.TryGetValue(out long whole) && whole is >= int.MinValue and <= int.MaxValue
            ? (int)whole
            : null;

    /// <summary>The settings file's new text: <paramref name="existing"/> (null or damaged = a new file) with the picture and quality set.</summary>
    public static string Merge(string? existing, ObsImportVideo? video, ObsImportQuality? quality)
    {
        JsonObject? root = null;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            try
            {
                root = JsonNode.Parse(existing) as JsonObject;
            }
            catch (JsonException)
            {
                root = null;
            }
        }

        root ??= new JsonObject { ["version"] = FormatVersion };
        if (root["version"] is null)
        {
            root["version"] = FormatVersion;
        }

        if (video is not null)
        {
            root["video"] = new JsonObject
            {
                ["baseWidth"] = video.BaseWidth,
                ["baseHeight"] = video.BaseHeight,
                ["outputWidth"] = video.OutputWidth,
                ["outputHeight"] = video.OutputHeight,
                ["fpsNumerator"] = video.FpsNumerator,
                ["fpsDenominator"] = video.FpsDenominator,
            };
        }

        if (quality is not null)
        {
            if (root["profile"] is not JsonObject profile)
            {
                profile = [];
                root["profile"] = profile;
            }

            // Simple output reads the encoder and both bitrates from SimpleOutput, as OBS does.
            Set(profile, "Output", "Mode", "Simple");
            Set(profile, "SimpleOutput", "VBitrate", quality.VideoBitrateKbps.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Set(profile, "SimpleOutput", "ABitrate", quality.AudioBitrateKbps.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Set(profile, "SimpleOutput", "StreamEncoder", quality.Encoder);
        }

        return root.ToJsonString(Indented);
    }

    /// <summary>Sets (or with null, removes) a profile value; categories and names match whatever their case, like the engine reads them.</summary>
    private static void Set(JsonObject profile, string category, string name, string? value)
    {
        JsonObject? target = null;
        foreach (var (key, node) in profile.ToList())
        {
            if (!string.Equals(key, category, StringComparison.OrdinalIgnoreCase) || node is not JsonObject section)
            {
                continue;
            }

            target ??= section;
            foreach (var existing in section.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                section.Remove(existing);
            }
        }

        if (value is null)
        {
            return;
        }

        if (target is null)
        {
            target = [];
            profile.Remove(category);
            profile[category] = target;
        }

        target[name] = value;
    }

    /// <summary>Writes a file so readers see the old or the new text, never half of it.</summary>
    public static void WriteAtomically(string path, string text)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".import.tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(text);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }
}
