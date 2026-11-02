namespace StreamStudio.Core.Processes;

/// <summary>
/// Exactly which process something is: Windows reuses process ids, so a process is only "the same one" when its id,
/// the moment it started and the program it runs all match.
/// </summary>
public sealed record ProcessIdentity(int ProcessId, DateTime StartTimeUtc, string ExecutablePath)
{
    public bool IsSameProcessAs(ProcessIdentity? other) =>
        other is not null
        && other.ProcessId == ProcessId
        && AsUtc(other.StartTimeUtc).Ticks == AsUtc(StartTimeUtc).Ticks
        && SamePath(other.ExecutablePath, ExecutablePath);

    /// <summary>True when <paramref name="path"/> is inside <paramref name="folder"/> (or one of its subfolders).</summary>
    public static bool IsUnder(string path, string folder)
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

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => value,
    };
}

/// <summary>Looks up and (only after checking it's still the same process) ends processes.</summary>
public interface IProcessInspector
{
    /// <summary>Who the process with this id is right now; null when it isn't running or Windows won't say.</summary>
    ProcessIdentity? Identify(int processId);

    /// <summary>
    /// Ends the process only if it is still exactly <paramref name="expected"/> (checked on the same handle that ends
    /// it, so a reused id can never be hit), then waits up to <paramref name="wait"/> for it to be gone.
    /// </summary>
    bool TryEnd(ProcessIdentity expected, TimeSpan wait);
}
