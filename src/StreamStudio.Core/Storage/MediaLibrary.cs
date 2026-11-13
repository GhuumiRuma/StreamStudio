using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

internal sealed class MediaLibrary(AppPaths paths, ILogger<MediaLibrary> logger) : IMediaLibrary
{
    private const string UnsupportedType = "That file type isn't supported. Sounds can be MP3, WAV or OGG; stickers can be PNG, JPG, GIF, WebP or WebM.";

    public async Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(path))
            {
                return MediaImportResult.Fail("Couldn't find that file. Check where it was saved and try again.");
            }

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            return await ImportAsync(stream, Path.GetFileName(path), expected, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MediaImportResult.Fail("Couldn't open that file — it may be in use by another program.");
        }
    }

    public async Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(paths.MediaDir);
        var tmp = Path.Combine(paths.MediaDir, MediaIds.New(".webm") + ".tmp");
        try
        {
            var maxCopy = expected switch
            {
                MediaKind.Audio => IMediaLibrary.MaxAudioBytes,
                MediaKind.Image => IMediaLibrary.MaxImageBytes,
                MediaKind.Video => IMediaLibrary.MaxVideoBytes,
                _ => IMediaLibrary.MaxVideoBytes,
            };
            var total = 0L;
            var buffer = new byte[64 * 1024];
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                while (true)
                {
                    var read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > maxCopy)
                    {
                        return MediaImportResult.Fail(SizeError(expected ?? MediaKind.Video));
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            if (total == 0)
            {
                return MediaImportResult.Fail("That file is empty. Pick a sound or sticker file with content.");
            }

            var header = await ReadHeaderAsync(tmp, cancellationToken).ConfigureAwait(false);
            var sniff = MediaSniffer.Sniff(header);
            if (sniff is null)
            {
                return MediaImportResult.Fail(UnsupportedType);
            }

            if (expected is not null && !KindMatchesExpected(sniff.Kind, expected.Value))
            {
                return MediaImportResult.Fail(ExpectedError(sniff.Kind, expected.Value));
            }

            var limit = sniff.Kind switch
            {
                MediaKind.Audio => IMediaLibrary.MaxAudioBytes,
                MediaKind.Image => IMediaLibrary.MaxImageBytes,
                MediaKind.Video => IMediaLibrary.MaxVideoBytes,
                _ => IMediaLibrary.MaxVideoBytes,
            };
            if (total > limit)
            {
                return MediaImportResult.Fail(SizeError(sniff.Kind));
            }

            var id = MediaIds.New(sniff.Extension);
            var finalPath = Path.Combine(paths.MediaDir, id);
            File.Move(tmp, finalPath, overwrite: false);
            return new MediaImportResult(id, sniff.Kind, sniff.Width, sniff.Height, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogWarning(ex, "Could not import a media file.");
            return MediaImportResult.Fail("Couldn't import that file. Check that Stream Studio can read it and try again.");
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    public string? GetPath(string? mediaId)
    {
        if (!MediaIds.IsValid(mediaId)) return null;
        var root = Path.GetFullPath(paths.MediaDir) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(paths.MediaDir, mediaId!));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        return path;
    }

    public void Delete(string? mediaId)
    {
        var path = GetPath(mediaId);
        if (path is not null)
        {
            TryDelete(path);
        }
    }

    private static async Task<byte[]> ReadHeaderAsync(string path, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer[..read];
    }

    private static bool KindMatchesExpected(MediaKind actual, MediaKind expected) => actual == expected || (expected == MediaKind.Image && actual == MediaKind.Video);

    private static string SizeError(MediaKind kind) => kind switch
    {
        MediaKind.Audio => "That sound is too big (the limit is 20 MB).",
        MediaKind.Image => "That sticker is too big (the limit is 25 MB).",
        MediaKind.Video => "That video sticker is too big (the limit is 50 MB).",
        _ => "That file is too big.",
    };

    private static string ExpectedError(MediaKind actual, MediaKind expected) => (actual, expected) switch
    {
        (MediaKind.Image, MediaKind.Audio) => "That's a picture — soundboard buttons need a sound file (MP3, WAV or OGG).",
        (MediaKind.Video, MediaKind.Audio) => "That's a video — soundboard buttons need a sound file (MP3, WAV or OGG).",
        (MediaKind.Audio, MediaKind.Image or MediaKind.Video) => "That's a sound — stickers need a picture or video file (PNG, JPG, GIF, WebP or WebM).",
        _ => "That file doesn't match what this tool needs.",
    };

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

internal sealed class MediaCleanupHostedService(AppPaths paths, IStudioService studioService, ILogger<MediaCleanupHostedService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = Task.Run(() => Cleanup(stoppingToken), CancellationToken.None);
        return Task.CompletedTask;
    }

    private void Cleanup(CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(paths.MediaDir);
            var cutoff = DateTimeOffset.Now.AddMinutes(-10);
            var mediaCleanupAllowed = studioService.LoadWarning is null;
            var referenced = MediaReferences.ReferencedIds(studioService.Current).ToHashSet(StringComparer.Ordinal);
            var deleted = 0;
            foreach (var file in Directory.EnumerateFiles(paths.MediaDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                var lastWrite = File.GetLastWriteTimeUtc(file);
                if (lastWrite > cutoff.UtcDateTime) continue;
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    MediaLibrary.TryDelete(file);
                    deleted++;
                    continue;
                }

                if (mediaCleanupAllowed && MediaIds.IsValid(name) && !referenced.Contains(name))
                {
                    MediaLibrary.TryDelete(file);
                    deleted++;
                }
            }

            logger.LogInformation("Media cleanup removed {Count} old files.", deleted);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Media cleanup could not finish.");
        }
    }
}

internal sealed record MediaSniff(MediaKind Kind, string Extension, int? Width, int? Height);

internal static class MediaSniffer
{
    public static MediaSniff? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 'I' && data[1] == 'D' && data[2] == '3') return new(MediaKind.Audio, ".mp3", null, null);
        if (IsMp3FrameSync(data)) return new(MediaKind.Audio, ".mp3", null, null);
        if (Ascii(data, 0, "RIFF") && Ascii(data, 8, "WAVE")) return new(MediaKind.Audio, ".wav", null, null);
        if (Ascii(data, 0, "OggS")) return new(MediaKind.Audio, ".ogg", null, null);
        if (data.Length >= 24 && data[..8].SequenceEqual(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return new(MediaKind.Image, ".png", ReadInt32Be(data, 16), ReadInt32Be(data, 20));
        }
        if (data.Length >= 10 && (Ascii(data, 0, "GIF87a") || Ascii(data, 0, "GIF89a")))
        {
            return new(MediaKind.Image, ".gif", ReadUInt16Le(data, 6), ReadUInt16Le(data, 8));
        }
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            var (w, h) = JpegSize(data);
            return new(MediaKind.Image, ".jpg", w, h);
        }
        if (Ascii(data, 0, "RIFF") && Ascii(data, 8, "WEBP"))
        {
            var (w, h) = WebpSize(data);
            return new(MediaKind.Image, ".webp", w, h);
        }
        if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3 && ContainsAscii(data, "webm"))
        {
            return new(MediaKind.Video, ".webm", null, null);
        }
        return null;
    }

    private static bool IsMp3FrameSync(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0) return false;
        return (data[1] & 0x06) != 0 &&
               (data[1] & 0x18) != 0x08 &&
               (data[2] & 0xF0) != 0xF0 &&
               (data[2] & 0x0C) != 0x0C;
    }
    private static bool Ascii(ReadOnlySpan<byte> data, int offset, string value) => data.Length >= offset + value.Length && data.Slice(offset, value.Length).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(value));
    private static bool ContainsAscii(ReadOnlySpan<byte> data, string value) => System.Text.Encoding.ASCII.GetString(data).Contains(value, StringComparison.OrdinalIgnoreCase);
    private static int ReadInt32Be(ReadOnlySpan<byte> d, int offset) => (d[offset] << 24) | (d[offset + 1] << 16) | (d[offset + 2] << 8) | d[offset + 3];
    private static int ReadUInt16Le(ReadOnlySpan<byte> d, int offset) => d[offset] | (d[offset + 1] << 8);
    private static int ReadUInt24Le(ReadOnlySpan<byte> d, int offset) => d[offset] | (d[offset + 1] << 8) | (d[offset + 2] << 16);

    private static (int? Width, int? Height) JpegSize(ReadOnlySpan<byte> data)
    {
        var i = 2;
        while (i + 9 < data.Length)
        {
            if (data[i] != 0xFF) { i++; continue; }
            var marker = data[i + 1];
            if (marker == 0xD9 || marker == 0xDA) break;
            var len = (data[i + 2] << 8) | data[i + 3];
            if (len < 2 || i + 2 + len > data.Length) break;
            if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7) || (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
            {
                return (((data[i + 7] << 8) | data[i + 8]), ((data[i + 5] << 8) | data[i + 6]));
            }
            i += 2 + len;
        }
        return (null, null);
    }

    private static (int? Width, int? Height) WebpSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30) return (null, null);
        if (Ascii(data, 12, "VP8X") && data.Length >= 30) return (ReadUInt24Le(data, 24) + 1, ReadUInt24Le(data, 27) + 1);
        if (Ascii(data, 12, "VP8L") && data.Length >= 25)
        {
            var bits = (uint)(data[21] | (data[22] << 8) | (data[23] << 16) | (data[24] << 24));
            return ((int)((bits & 0x3FFF) + 1), (int)(((bits >> 14) & 0x3FFF) + 1));
        }
        if (Ascii(data, 12, "VP8 ") && data.Length >= 30 && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
        {
            return (ReadUInt16Le(data, 26) & 0x3FFF, ReadUInt16Le(data, 28) & 0x3FFF);
        }
        return (null, null);
    }
}

public static class MediaReferences
{
    public static IEnumerable<string> ReferencedIds(StudioState state)
    {
        foreach (var sound in state.Soundboards.SelectMany(b => b.Sounds)) if (MediaIds.IsValid(sound.MediaId)) yield return sound.MediaId;
        foreach (var sticker in state.Stickers) if (MediaIds.IsValid(sticker.MediaId)) yield return sticker.MediaId;
        foreach (var goal in state.Goals) if (MediaIds.IsValid(goal.CelebrationSoundMediaId)) yield return goal.CelebrationSoundMediaId!;
        foreach (var timer in state.Timers) if (MediaIds.IsValid(timer.EndSoundMediaId)) yield return timer.EndSoundMediaId!;
        foreach (var screen in state.Screens)
        {
            if (MediaIds.IsValid(screen.Background?.MediaId)) yield return screen.Background!.MediaId!;
            if (MediaIds.IsValid(screen.MusicMediaId)) yield return screen.MusicMediaId!;
        }

        foreach (var rule in state.Alerts?.Rules ?? [])
        {
            if (MediaIds.IsValid(rule?.SoundMediaId)) yield return rule!.SoundMediaId!;
            if (MediaIds.IsValid(rule?.ImageMediaId)) yield return rule!.ImageMediaId!;
        }

        foreach (var reward in state.Alerts?.SoundRewards ?? [])
        {
            if (MediaIds.IsValid(reward?.SoundMediaId)) yield return reward!.SoundMediaId!;
        }
    }
}
