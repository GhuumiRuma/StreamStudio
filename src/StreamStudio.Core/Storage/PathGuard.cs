namespace StreamStudio.Core.Storage;

/// <summary>Checks that a path stays inside the folder it should, so a name can't climb out of it with <c>..</c>.</summary>
public static class PathGuard
{
    /// <summary>True when <paramref name="path"/> is inside <paramref name="folder"/> (or one of its subfolders), not the folder itself.</summary>
    public static bool IsUnder(string? path, string? folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder))
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
