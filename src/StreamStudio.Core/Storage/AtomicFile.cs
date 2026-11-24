using System.Text;

namespace StreamStudio.Core.Storage;

/// <summary>
/// Writes a file in one step: the new content goes to a temporary file beside it, then replaces the old one, so a crash or a
/// reader never sees half a file.
/// </summary>
internal static class AtomicFile
{
    public const string TemporarySuffix = ".tmp";

    public static void WriteText(string path, string text, Encoding encoding, string temporarySuffix = TemporarySuffix) =>
        Write(path, temporarySuffix, temporary => File.WriteAllText(temporary, text, encoding));

    public static void WriteBytes(string path, byte[] bytes, string temporarySuffix = TemporarySuffix) =>
        Write(path, temporarySuffix, temporary => File.WriteAllBytes(temporary, bytes));

    /// <summary>
    /// Same, but the bytes reach the disk before the swap. When the file already exists it is replaced, and the old copy
    /// is kept at <paramref name="backupPath"/> if one is given.
    /// </summary>
    public static void WriteDurably(string path, byte[] bytes, string? backupPath = null)
    {
        var temporary = path + TemporarySuffix;
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, backupPath, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporary, path, overwrite: true);
        }
    }

    /// <summary>Deletes a file if it is there. A file that is still in use, or can't be reached, is left for next time.</summary>
    public static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Write(string path, string temporarySuffix, Action<string> writeTemporary)
    {
        var temporary = path + temporarySuffix;
        try
        {
            writeTemporary(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }
}
