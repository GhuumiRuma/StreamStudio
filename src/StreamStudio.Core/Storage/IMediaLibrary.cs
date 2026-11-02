using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

/// <summary>
/// The media library (%APPDATA%\StreamStudio\media). Imports are validated by content (magic bytes), size-limited
/// and stored under a new random id (see <see cref="MediaIds"/>); original file names are never used as paths.
/// </summary>
public interface IMediaLibrary
{
    public const long MaxAudioBytes = 20L * 1024 * 1024;
    public const long MaxImageBytes = 25L * 1024 * 1024;
    public const long MaxVideoBytes = 50L * 1024 * 1024;

    /// <summary>Validates and stores a file. Never throws for bad input: returns a result with a plain-language error instead.</summary>
    /// <param name="expected">Restrict to one kind (e.g. Audio for a soundboard), or null for any supported kind. Image means a visual sticker and accepts images or WebM video.</param>
    Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default);

    Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default);

    /// <summary>Full path of a stored file, or null when the id is invalid or the file is missing.</summary>
    string? GetPath(string? mediaId);

    /// <summary>Deletes a stored file (no-op for invalid or missing ids).</summary>
    void Delete(string? mediaId);
}

/// <summary>Result of an import. Width/Height are filled for images and videos when they can be read from the header.</summary>
public sealed record MediaImportResult(string? MediaId, MediaKind? Kind, int? Width, int? Height, string? Error)
{
    public bool Success => MediaId is not null;

    public static MediaImportResult Fail(string error) => new(null, null, null, null, error);
}

/// <summary>How the in-app WebView reaches media files (a WebView2 virtual host mapped to the media folder).</summary>
public static class MediaUrls
{
    public const string PreviewHost = "streamstudio-media.example";
    public const string PreviewBaseUrl = "https://" + PreviewHost + "/";
}

