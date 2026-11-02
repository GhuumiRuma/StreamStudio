using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StreamStudio.Core.Processes;

public sealed partial class Win32ProcessInspector : IProcessInspector
{
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint StillActive = 259;
    private const uint WaitObject0 = 0;

    public static Win32ProcessInspector Instance { get; } = new();

    public ProcessIdentity? Identify(int processId)
    {
        if (processId <= 0 || !OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        return handle.IsInvalid ? null : Read(handle, processId);
    }

    public bool TryEnd(ProcessIdentity expected, TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.ProcessId <= 0 || !OperatingSystem.IsWindows())
        {
            return false;
        }

        using var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessTerminate | Synchronize, false, (uint)expected.ProcessId);
        if (handle.IsInvalid)
        {
            return false;
        }

        // Checked on the handle that ends it: while it's open, the id can't be handed to another process.
        if (!expected.IsSameProcessAs(Read(handle, expected.ProcessId)))
        {
            return false;
        }

        if (!TerminateProcess(handle, 1))
        {
            return false;
        }

        var milliseconds = (uint)Math.Clamp(wait.TotalMilliseconds, 0, int.MaxValue);
        return WaitForSingleObject(handle, milliseconds) == WaitObject0;
    }

    private static ProcessIdentity? Read(SafeProcessHandle handle, int processId)
    {
        if (!GetExitCodeProcess(handle, out var code) || code != StillActive)
        {
            return null;
        }

        if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            return null;
        }

        var buffer = new char[32768];
        var length = (uint)buffer.Length;
        bool ok;
        unsafe
        {
            fixed (char* name = buffer)
            {
                ok = QueryFullProcessImageNameW(handle, 0, name, ref length);
            }
        }

        if (!ok || length == 0)
        {
            return null;
        }

        return new ProcessIdentity(processId, DateTime.FromFileTimeUtc(creation), LongPath(new string(buffer, 0, (int)length)));
    }

    /// <summary>
    /// The path with any short (8.3) folder names written out in full (C:\Users\RUNNER~1 → C:\Users\runneradmin), so
    /// the same file always compares equal. Paths that don't exist come back unchanged.
    /// </summary>
    public static string LongPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.Contains('~', StringComparison.Ordinal) || !OperatingSystem.IsWindows())
        {
            return path;
        }

        var buffer = new char[32768];
        uint length;
        unsafe
        {
            fixed (char* longPath = buffer)
            {
                length = GetLongPathNameW(path, longPath, (uint)buffer.Length);
            }
        }

        return length is > 0 and < 32768 ? new string(buffer, 0, (int)length) : path;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial uint GetLongPathNameW(string shortPath, char* longPath, uint bufferLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(SafeProcessHandle process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* exeName, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
