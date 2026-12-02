using System.Diagnostics.CodeAnalysis;

namespace StreamStudio.Core.Common;

/// <summary>
/// Deleting a file or folder that may be in use. One that's still open somewhere, or can't be reached, stays where it is
/// to be removed another time, instead of stopping the work; anything else wrong reaches the caller.
/// </summary>
internal static class SafeFile
{
    /// <summary>Deletes a file if it's there. Nothing happens for null.</summary>
    public static void TryDelete(string? path) => TryDelete(path, out _);

    /// <summary>Deletes a file if it's there. False, with what stopped it, when the file is in use or can't be reached.</summary>
    public static bool TryDelete(string? path, [NotNullWhen(false)] out Exception? problem)
    {
        problem = null;
        if (path is null) return true;
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex;
            return false;
        }
    }

    /// <summary>
    /// Deletes a folder, with everything in it when <paramref name="recursive"/>. False when it's in use, missing or can't be
    /// reached; with <paramref name="anyProblem"/>, any failure at all leaves it there instead of reaching the caller.
    /// </summary>
    public static bool TryDeleteFolder(string path, bool recursive, bool anyProblem = false)
    {
        try
        {
            Directory.Delete(path, recursive);
            return true;
        }
        catch (Exception ex) when (anyProblem || ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes a folder, with everything in it when <paramref name="recursive"/>. False, with what stopped it, when it's in use, missing or can't be reached.</summary>
    public static bool TryDeleteFolder(string path, bool recursive, [NotNullWhen(false)] out Exception? problem)
    {
        try
        {
            Directory.Delete(path, recursive);
            problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex;
            return false;
        }
    }
}
