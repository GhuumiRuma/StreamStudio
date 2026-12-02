using System.ComponentModel;
using System.Diagnostics;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Processes;

/// <summary>Ending a program and every program it started, when it may already have gone.</summary>
internal static class ProcessKill
{
    /// <summary>
    /// Ends <paramref name="process"/> and the programs it started. False when it couldn't: it had already gone, it was
    /// never started, or Windows wouldn't let it.
    /// </summary>
    public static bool TryKillTree(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ends <paramref name="process"/> and the programs it started, unless it has already ended. A failure
    /// <paramref name="ignore"/> accepts gives false; any other reaches the caller.
    /// </summary>
    public static bool TryKillTree(IChildProcess process, Func<Exception, bool> ignore)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(ignore);
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception ex) when (ignore(ex))
        {
            return false;
        }
    }
}
