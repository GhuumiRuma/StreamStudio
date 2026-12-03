using StreamStudio.CloudLibrary;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>A file that may be sent, and what it was found to be.</summary>
public sealed record CloudUploadCandidate(string Path, CloudAssetKind Kind, CloudAssetRole Role, string MimeType, long Bytes, string Name);

/// <summary>Decides whether a local file may go to the library. It goes by what the bytes are, never by the name, and only a
/// finished recording or clip from the recordings folders is accepted as video.</summary>
public sealed class CloudUploadEligibility(AppPaths paths)
{
    /// <summary>The reason given when a file is open elsewhere. It's temporary, so it is never remembered as a refusal.</summary>
    public const string StillWriting = "That file can't be read right now. It may still be recording.";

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

            if (role is CloudAssetRole.Recording or CloudAssetRole.Clip)
            {
                var folder = role == CloudAssetRole.Clip ? paths.StreamClipsDir : paths.StreamRecordingsDir;
                if (!PathGuard.IsUnder(full, folder)
                    || !string.Equals(info.Extension, ".mp4", StringComparison.OrdinalIgnoreCase))
                    return Fail("Only finished recordings and clips can be sent.", out problem);
            }

            // Reading with no sharing fails while a recording is still being written, so unfinished files are turned away.
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            var header = new byte[16];
            var read = stream.Read(header, 0, header.Length);
            if (Sniff(header.AsSpan(0, read)) is not var (kind, mime))
                return Fail("That kind of file isn't supported.", out problem);
            if (!CloudLibraryRules.RoleMatchesKind(role, kind))
                return Fail("That file doesn't fit where it was chosen.", out problem);

            return new CloudUploadCandidate(full, kind, role, mime, info.Length, System.IO.Path.GetFileName(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(StillWriting, out problem);
        }
    }

    internal static (CloudAssetKind Kind, string Mime)? Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 12 && h[4] == 'f' && h[5] == 't' && h[6] == 'y' && h[7] == 'p') return (CloudAssetKind.Video, "video/mp4");
        if (h.Length >= 4 && h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return (CloudAssetKind.Video, "video/webm");
        if (h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WAVE"u8)) return (CloudAssetKind.Audio, "audio/wav");
        if (h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8)) return (CloudAssetKind.Image, "image/webp");
        if (h.Length >= 4 && h[..4].SequenceEqual("OggS"u8)) return (CloudAssetKind.Audio, "audio/ogg");
        if (h.Length >= 3 && h[..3].SequenceEqual("ID3"u8)) return (CloudAssetKind.Audio, "audio/mpeg");
        if (h.Length >= 2 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0) return (CloudAssetKind.Audio, "audio/mpeg");
        if (h.Length >= 8 && h[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return (CloudAssetKind.Image, "image/png");
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return (CloudAssetKind.Image, "image/jpeg");
        if (h.Length >= 6 && (h[..6].SequenceEqual("GIF87a"u8) || h[..6].SequenceEqual("GIF89a"u8))) return (CloudAssetKind.Image, "image/gif");
        return null;
    }

    private static CloudUploadCandidate? Fail(string reason, out string? problem)
    {
        problem = reason;
        return null;
    }
}
