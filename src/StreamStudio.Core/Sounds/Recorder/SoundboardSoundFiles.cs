using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Sounds.Recorder;

/// <summary>A sound on a Stream Studio soundboard and the safe local file it uses.</summary>
public sealed record SoundboardSoundFile(string Name, string Path);

/// <summary>The readable sounds found on the current soundboards, plus any sound buttons whose files could not be used.</summary>
public sealed record SoundboardSoundSnapshot(IReadOnlyList<SoundboardSoundFile> Files, int Found, int Unreadable);

/// <summary>
/// Resolves soundboard media ids without ever changing the soundboards or following a path supplied by saved state.
/// </summary>
public static class SoundboardSoundFiles
{
    private const string FallbackName = "Soundboard sound";
    private const int AudioIdLength = RecordingFiles.IdLength + 1 + 3;

    public static SoundboardSoundSnapshot Read(StudioState? state, string mediaDirectory)
    {
        ArgumentNullException.ThrowIfNull(mediaDirectory);

        var files = new List<SoundboardSoundFile>();
        var found = 0;
        var unreadable = 0;
        foreach (var soundboard in state?.Soundboards ?? [])
        {
            foreach (var sound in soundboard?.Sounds ?? [])
            {
                found++;
                var path = sound is null ? null : FileFor(sound.MediaId, mediaDirectory);
                if (sound is null || path is null)
                {
                    unreadable++;
                    continue;
                }

                files.Add(new SoundboardSoundFile(NameFor(sound), path));
            }
        }

        return new SoundboardSoundSnapshot(files, found, unreadable);
    }

    private static string NameFor(SoundItem sound)
    {
        if (!string.IsNullOrWhiteSpace(sound.Name))
        {
            return sound.Name;
        }

        var original = Path.GetFileNameWithoutExtension(sound.OriginalFileName);
        return string.IsNullOrWhiteSpace(original) ? FallbackName : original;
    }

    private static string? FileFor(string? mediaId, string mediaDirectory)
    {
        if (mediaId is null || mediaId.Length != AudioIdLength || !MediaIds.IsValid(mediaId) || MediaIds.KindOf(mediaId) != MediaKind.Audio)
        {
            return null;
        }

        try
        {
            var root = Path.GetFullPath(mediaDirectory);
            var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(prefix, mediaId));
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(full), mediaId, StringComparison.Ordinal))
            {
                return null;
            }

            var info = new FileInfo(full);
            return info.Exists && info.LinkTarget is null ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
