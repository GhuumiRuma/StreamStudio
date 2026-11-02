namespace StreamStudio.Core.Obs;

/// <summary>
/// Pictures picked from the media library get their own copy for OBS (in <c>obs-pictures</c>), so deleting a sticker
/// never leaves a scene with a missing picture.
/// </summary>
public static class ObsPictureFiles
{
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
