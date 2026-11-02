namespace StreamStudio.Core.Recording;

/// <summary>
/// A sound she recorded and saved: a WAV file in a temporary folder, waiting to be imported (which copies it into her
/// library). Call <see cref="Discard"/> once it has been imported, or if it isn't going to be.
/// </summary>
public sealed class RecordedSound
{
    private readonly string? _ownedFolder;

    public RecordedSound(string filePath, string name, string? ownedFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        FilePath = filePath;
        Name = name;
        _ownedFolder = ownedFolder;
    }

    public string FilePath { get; }

    /// <summary>What she called it, made safe to use as a file name. The file is called this too.</summary>
    public string Name { get; }

    /// <summary>
    /// Deletes the file, and the folder it was made in once that's empty. Nothing else is touched (the folder is never
    /// emptied), and this never fails: a file that's already gone, or in use, is left as it is.
    /// </summary>
    public void Discard()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (_ownedFolder is null)
        {
            return;
        }

        try
        {
            Directory.Delete(_ownedFolder, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
