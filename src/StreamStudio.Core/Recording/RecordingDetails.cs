using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamStudio.Core.Recording;

/// <summary>
/// What Stream Studio knows about a video it recorded, kept beside it as "&lt;video&gt;.mp4.streamstudio.json": whether
/// the file has a voice-only second sound track, and the moments she marked (seconds into the video).
/// </summary>
public sealed record RecordingDetails(
    [property: JsonPropertyName("voiceTrack")] bool VoiceTrack,
    [property: JsonPropertyName("marks")] IReadOnlyList<double> Marks)
{
    public const string Suffix = ".streamstudio.json";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static RecordingDetails Empty { get; } = new(false, []);

    public static string PathFor(string videoPath) => videoPath + Suffix;

    /// <summary>The details, or <see cref="Empty"/> when there are none or they can't be read.</summary>
    public static RecordingDetails Read(string videoPath)
    {
        try
        {
            var path = PathFor(videoPath);
            if (!File.Exists(path)) return Empty;
            var details = JsonSerializer.Deserialize<RecordingDetails>(File.ReadAllBytes(path), Options);
            if (details is null) return Empty;
            var marks = (details.Marks ?? []).Where(m => double.IsFinite(m) && m >= 0).Order().ToArray();
            return details with { Marks = marks };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Empty;
        }
    }

    /// <summary>Writes the details beside the video (replacing them in one step, so a crash never leaves half a file).</summary>
    public void Write(string videoPath)
    {
        var path = PathFor(videoPath);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this, Options));
        File.Move(temporary, path, overwrite: true);
    }
}
