using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

/// <summary>The read-only registry and token checks game capture's hook-folder guard needs (see GameCaptureHooks).</summary>
internal static unsafe partial class Win32
{
    public const int ERROR_SUCCESS = 0;
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const uint KEY_READ = 0x20019;
    public const uint KEY_WOW64_64KEY = 0x0100;
    public const uint KEY_WOW64_32KEY = 0x0200;

    public static nint HKEY_CURRENT_USER => unchecked((int)0x80000001);

    public static nint HKEY_LOCAL_MACHINE => unchecked((int)0x80000002);

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int RegOpenKeyExW(nint key, string subKey, uint options, uint samDesired, nint* result);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int RegQueryValueExW(nint key, string valueName, nint reserved, uint* type, byte* data, uint* dataSize);

    [LibraryImport("advapi32.dll")]
    public static partial int RegCloseKey(nint key);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CheckTokenMembership(nint token, byte* sid, int* isMember);
}
