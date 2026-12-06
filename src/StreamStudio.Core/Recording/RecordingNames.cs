using System.Globalization;
using System.Text;

namespace StreamStudio.Core.Recording;

/// <summary>Safe names for recorded sounds, streams and clips.</summary>
public static class RecordingNames
{
    public const string DefaultName = "My recording";
    public const int MaxLength = 60;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// What she typed, with anything a file's name can't hold turned into a space, extra spaces and trailing dots
    /// removed, and no more than <see cref="MaxLength"/> characters. Nothing left is <see cref="DefaultName"/>. Names
    /// Windows keeps for itself ("CON") get "My " in front.
    /// </summary>
    public static string Sanitize(string? name) => Sanitize(name, DefaultName);

    internal static string StreamFileName(DateTimeOffset timestamp, string? title) =>
        TimestampedFileName("Stream", timestamp, title);

    internal static string ClipFileName(DateTimeOffset timestamp, string? title) =>
        TimestampedFileName("Clip", timestamp, title);

    internal static string AvailableFile(string folder, string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var candidate = Path.Combine(folder, fileName);
        for (var copy = 2; Taken(candidate); copy++)
            candidate = Path.Combine(folder, $"{stem}-{copy}{extension}");
        return candidate;
    }

    private static string TimestampedFileName(string kind, DateTimeOffset timestamp, string? title) =>
        $"{kind}-{timestamp.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}-{Sanitize(title, kind)}.mp4";

    private static bool Taken(string path) =>
        File.Exists(path)
        || Directory.Exists(path)
        || File.Exists(path + ".partial")
        || File.Exists(path + RecordingStorage.MarkerSuffix);

    private static string Sanitize(string? name, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder();
        var space = true;
        foreach (var character in name ?? string.Empty)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character) || Array.IndexOf(invalid, character) >= 0)
            {
                if (!space)
                {
                    builder.Append(' ');
                    space = true;
                }

                continue;
            }

            builder.Append(character);
            space = false;
        }

        var cleaned = builder.ToString().Trim();
        var firstPart = cleaned.Split('.', 2)[0].TrimEnd();
        if (DeviceNames.Contains(firstPart))
        {
            cleaned = "My " + cleaned;
        }

        if (cleaned.Length > MaxLength)
        {
            var cut = MaxLength;
            if (char.IsHighSurrogate(cleaned[cut - 1]))
            {
                cut--;
            }

            cleaned = cleaned[..cut];
        }

        cleaned = cleaned.TrimEnd(' ', '.');
        return cleaned.Length == 0 ? fallback : cleaned;
    }
}
