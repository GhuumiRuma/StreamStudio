using System.Text.RegularExpressions;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

/// <summary>
/// Media library naming. Every imported file is stored in <see cref="AppPaths.MediaDir"/> as
/// "&lt;32 lowercase hex&gt;.&lt;ext&gt;"; that file name is the media id used by the studio model and the
/// overlay's /media/&lt;id&gt; endpoint. Anything that doesn't match <see cref="IsValid"/> must be rejected.
/// </summary>
public static partial class MediaIds
{
    private static readonly Dictionary<string, (MediaKind Kind, string ContentType)> Types = new(StringComparer.Ordinal)
    {
        [".mp3"] = (MediaKind.Audio, "audio/mpeg"),
        [".wav"] = (MediaKind.Audio, "audio/wav"),
        [".ogg"] = (MediaKind.Audio, "audio/ogg"),
        [".png"] = (MediaKind.Image, "image/png"),
        [".jpg"] = (MediaKind.Image, "image/jpeg"),
        [".gif"] = (MediaKind.Image, "image/gif"),
        [".webp"] = (MediaKind.Image, "image/webp"),
        [".webm"] = (MediaKind.Video, "video/webm"),
    };

    public static IReadOnlyCollection<string> Extensions => Types.Keys;

    public static bool IsValid(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>Creates a new id for a file with the given extension (".png" or "png"; ".jpeg" becomes ".jpg").</summary>
    public static string New(string extension)
    {
        var ext = NormalizeExtension(extension)
            ?? throw new ArgumentException($"Unsupported media type '{extension}'.", nameof(extension));
        return Guid.NewGuid().ToString("N") + ext;
    }

    public static string? NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        var ext = extension.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.'))
        {
            ext = "." + ext;
        }

        if (ext == ".jpeg")
        {
            ext = ".jpg";
        }

        return Types.ContainsKey(ext) ? ext : null;
    }

    public static MediaKind? KindOf(string id) =>
        IsValid(id) && Types.TryGetValue(Path.GetExtension(id), out var t) ? t.Kind : null;

    public static string? ContentTypeOf(string id) =>
        IsValid(id) && Types.TryGetValue(Path.GetExtension(id), out var t) ? t.ContentType : null;

    [GeneratedRegex(@"^[a-f0-9]{32}\.(mp3|wav|ogg|png|jpg|gif|webp|webm)$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
