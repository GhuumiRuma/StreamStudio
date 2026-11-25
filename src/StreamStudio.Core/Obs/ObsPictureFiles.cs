using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Pictures picked from the media library get their own copy for OBS (in <c>obs-pictures</c>), so deleting a sticker
/// never leaves a scene with a missing picture.
/// </summary>
public static class ObsPictureFiles
{
    /// <summary>
    /// Copies a picture from Stream Studio's media into the folder OBS shows pictures from, so OBS keeps showing it even
    /// if the sticker is deleted. Returns the copy's path; throws with a plain message when it can't.
    /// </summary>
    public static async Task<string> CopyFromMediaAsync(IMediaLibrary media, AppPaths paths, string mediaId, bool builtIn)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(paths);
        var path = media.GetPath(mediaId) ?? throw new InvalidOperationException("That picture isn't in your media any more. Pick another one.");
        var folder = paths.ObsPicturesDir;
        try
        {
            return await Task.Run(() => CopyForObs(path, folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            const string message = "Couldn't copy the picture for OBS. Check there's space on your PC and try again.";
            throw new InvalidOperationException(builtIn ? EngineWording.ForEngine(message) : message, ex);
        }
    }

    /// <summary>Copies <paramref name="sourcePath"/> into <paramref name="picturesDir"/> (reusing an identical copy) and returns the copy's path.</summary>
    public static string CopyForObs(string sourcePath, string picturesDir)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentException.ThrowIfNullOrEmpty(picturesDir);
        var source = new FileInfo(sourcePath);
        if (!source.Exists)
        {
            throw new InvalidOperationException("That picture isn't in your media any more.");
        }

        Directory.CreateDirectory(picturesDir);
        var target = new FileInfo(Path.Combine(picturesDir, source.Name));
        if (!target.Exists || target.Length != source.Length)
        {
            source.CopyTo(target.FullName, overwrite: true);
        }

        return target.FullName;
    }
}
