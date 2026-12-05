using StreamStudio.CloudLibrary;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>
/// A file that may be sent, and what it was found to be. <see cref="Kind"/>, <see cref="MimeType"/> and <see cref="Name"/> say
/// what the library will keep, which is the file after its <see cref="Conversion"/>. <see cref="Path"/> and <see cref="Bytes"/> are the
/// file on this PC until it has been converted.
/// </summary>
public sealed record CloudUploadCandidate(
    string Path, CloudAssetKind Kind, CloudAssetRole Role, string MimeType, long Bytes, string Name,
    CloudConversion Conversion = CloudConversion.None);

/// <summary>Decides whether a local file may go to the library. It goes by what the bytes are, never by the name, and only a
/// finished recording or clip from the recordings folders is accepted as video. Sounds and artwork that aren't in a format the
/// library keeps come back with the conversion they need. A WebM sticker has none: it is turned away and stays on this PC.</summary>
public sealed class CloudUploadEligibility(AppPaths paths)
{
    /// <summary>The reason given when a file is open elsewhere. It's temporary, so it is never remembered as a refusal.</summary>
    public const string StillWriting = "That file can't be read right now. It may still be recording.";

    private const string NotSupported = "That kind of file isn't supported.";

    // A sticker can't be brought back from an MP4, which would also fill in its see-through areas, so a WebM sticker stays here as it is.
    private const string StickerStaysHere = "The library doesn't keep WebM stickers, so this one stays on this PC.";

    private const string Webm = "video/webm";

    /// <summary>The candidate, or null with a plain reason in <paramref name="problem"/>.</summary>
    public CloudUploadCandidate? Check(string path, CloudAssetRole role, out string? problem)
    {
        problem = null;
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            var info = new FileInfo(full);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return Fail("That file isn't available.", out problem);
            if (info.Length is < 1 or > CloudLibraryRules.MaxAssetBytes)
                return Fail("That file is empty or too large.", out problem);

            var finishedVideo = role is CloudAssetRole.Recording or CloudAssetRole.Clip;
            if (finishedVideo)
            {
                var folder = role == CloudAssetRole.Clip ? paths.StreamClipsDir : paths.StreamRecordingsDir;
                if (!PathGuard.IsUnder(full, folder)
                    || !string.Equals(info.Extension, ".mp4", StringComparison.OrdinalIgnoreCase))
                    return Fail("Only finished recordings and clips can be sent.", out problem);
            }

            // Reading with no sharing fails while a recording is still being written, so unfinished files are turned away.
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            var header = new byte[CloudConversions.HeaderBytes];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (Sniff(header.AsSpan(0, read)) is not var (kind, found))
                return Fail(NotSupported, out problem);

            // Recordings and clips are sent exactly as they were made: a long video is never re-encoded.
            var conversion = CloudConversions.For(found, header.AsSpan(0, read));
            if (finishedVideo && conversion != CloudConversion.None)
                return Fail(NotSupported, out problem);
            if (!CloudLibraryRules.RoleMatchesKind(role, kind))
                return Fail("That file doesn't fit where it was chosen.", out problem);

            // What isn't converted has to be a format the library keeps as it is. WebM is only recognised so a sticker is told why.
            if (conversion == CloudConversion.None && !CloudFileFormats.IsAllowed(kind, found))
                return Fail(found == Webm && role == CloudAssetRole.Artwork ? StickerStaysHere : NotSupported, out problem);

            var mime = CloudConversions.MimeAfter(conversion, found);
            return new CloudUploadCandidate(full, kind, role, mime, info.Length, CloudFileFormats.NameFor(System.IO.Path.GetFileName(full), mime), conversion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(StillWriting, out problem);
        }
    }

    /// <summary>What the first bytes of a file say it is, whatever it's called and whether or not the library keeps that format.</summary>
    internal static (CloudAssetKind Kind, string Mime)? Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 12 && h[4] == 'f' && h[5] == 't' && h[6] == 'y' && h[7] == 'p') return (CloudAssetKind.Video, CloudFileFormats.Mp4);
        if (h.Length >= 4 && h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return (CloudAssetKind.Video, Webm);
        if (h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WAVE"u8)) return (CloudAssetKind.Audio, "audio/wav");
        if (h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8)) return (CloudAssetKind.Image, "image/webp");
        if (h.Length >= 4 && h[..4].SequenceEqual("OggS"u8)) return (CloudAssetKind.Audio, "audio/ogg");
        if (h.Length >= 3 && h[..3].SequenceEqual("ID3"u8)) return (CloudAssetKind.Audio, CloudFileFormats.Mp3);
        if (IsMpegAudioFrame(h)) return (CloudAssetKind.Audio, CloudFileFormats.Mp3);
        if (h.Length >= 8 && h[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return (CloudAssetKind.Image, CloudFileFormats.Png);
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return (CloudAssetKind.Image, CloudFileFormats.Jpeg);
        if (h.Length >= 6 && (h[..6].SequenceEqual("GIF87a"u8) || h[..6].SequenceEqual("GIF89a"u8))) return (CloudAssetKind.Image, CloudFileFormats.Gif);
        return null;
    }

    // The first bytes of an MP3 with no tag in front of it: a frame header that says layer III. Sound in layer I or II starts
    // the same way but isn't an MP3, and AAC in an ADTS stream has zeros where the layer goes. A reserved version is turned away too.
    private static bool IsMpegAudioFrame(ReadOnlySpan<byte> h) =>
        h.Length >= 2 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0 && (h[1] & 0x18) != 0x08 && (h[1] & 0x06) == 0x02;

    private static CloudUploadCandidate? Fail(string reason, out string? problem)
    {
        problem = reason;
        return null;
    }
}
