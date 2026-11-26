using Microsoft.Extensions.Logging;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Sounds.Recorder;

/// <summary>
/// Brings the sounds that are already on her soundboards into My recordings (0.14.0), so every Record area can use them.
/// Her soundboard isn't changed in any way: this only looks at which sounds are there, and copies their files.
/// </summary>
public interface ISoundboardImporter
{
    /// <summary>
    /// Copies each sound on her soundboards into My recordings, under the name it has on the soundboard. A sound that is
    /// already in My recordings is left out, so doing this again adds nothing. One that can't be found or read is skipped
    /// and counted. This never throws.
    /// </summary>
    Task<ImportOutcome> ImportAsync();
}

/// <summary>
/// Finds the sound files on her soundboards. It only ever reads: the studio settings are not written to (there is no
/// way to from here), and nothing in the media folder is changed, moved or deleted. A soundboard sound is a file name in
/// the studio settings, which is treated as untrusted: it must be a name Stream Studio makes, and the file must be
/// directly inside the media folder.
/// </summary>
public sealed class SoundboardImporter : ISoundboardImporter
{
    private const string FallbackName = "Soundboard sound";

    // A media id for a sound is 32 letters and digits, a dot and a 3-letter ending (mp3, wav or ogg).
    private const int AudioIdLength = RecordingFiles.IdLength + 1 + 3;

    private readonly IStudioStateProvider _studio;
    private readonly AppPaths _paths;
    private readonly IRecordingLibrary _library;
    private readonly ILogger<SoundboardImporter> _logger;

    public SoundboardImporter(IStudioStateProvider studio, AppPaths paths, IRecordingLibrary library, ILogger<SoundboardImporter> logger)
    {
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(logger);
        _studio = studio;
        _paths = paths;
        _library = library;
        _logger = logger;
    }

    public async Task<ImportOutcome> ImportAsync()
    {
        try
        {
            var (candidates, found, unreadable) = await Task.Run(Gather).ConfigureAwait(false);
            var outcome = candidates.Count > 0
                ? await _library.ImportFilesAsync(candidates).ConfigureAwait(false)
                : new ImportOutcome(0, 0, 0, 0);
            _logger.LogInformation(
                "Soundboard sounds were looked at for My recordings: {Found} found, {Unreadable} couldn't be read.",
                found,
                unreadable);
            return outcome with { Found = found, Skipped = outcome.Skipped + unreadable };
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Bringing in the soundboard sounds hit a problem it didn't expect ({Problem}).", RecordingFiles.Describe(ex));
            return ImportOutcome.Failed(RecordingFiles.ProblemFor(ex));
        }
    }

    private (List<ImportCandidate> Candidates, int Found, int Unreadable) Gather()
    {
        var candidates = new List<ImportCandidate>();
        var found = 0;
        var unreadable = 0;
        foreach (var soundboard in _studio.Current?.Soundboards ?? [])
        {
            foreach (var sound in soundboard?.Sounds ?? [])
            {
                found++;
                var path = sound is null ? null : FileFor(sound.MediaId);
                if (sound is null || path is null)
                {
                    unreadable++;
                    continue;
                }

                candidates.Add(new ImportCandidate(path, NameFor(sound)));
            }
        }

        return (candidates, found, unreadable);
    }

    /// <summary>What the sound is called on her soundboard, or what its file was called when it has no name.</summary>
    private static string NameFor(SoundItem sound)
    {
        if (!string.IsNullOrWhiteSpace(sound.Name))
        {
            return sound.Name;
        }

        var original = Path.GetFileNameWithoutExtension(sound.OriginalFileName);
        return string.IsNullOrWhiteSpace(original) ? FallbackName : original;
    }

    /// <summary>The sound file for a soundboard sound, or null unless it is a real sound file directly in the media folder.</summary>
    private string? FileFor(string? mediaId)
    {
        if (mediaId is null || mediaId.Length != AudioIdLength || !MediaIds.IsValid(mediaId) || MediaIds.KindOf(mediaId) != MediaKind.Audio)
        {
            return null;
        }

        try
        {
            var root = Path.GetFullPath(_paths.MediaDir);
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
