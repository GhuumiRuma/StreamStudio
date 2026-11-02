using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StreamStudio.Core.Relay.Native;

internal sealed partial class KeepAwakeRequest : IDisposable
{
    private readonly SafeFileHandle? _handle;
    private readonly IntPtr _reason;
    private bool _active;

    public KeepAwakeRequest(string reason)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _reason = Marshal.StringToHGlobalUni(reason);
        var context = new REASON_CONTEXT
        {
            Version = POWER_REQUEST_CONTEXT_VERSION,
            Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
            Reason = _reason,
        };
        _handle = PowerCreateRequest(ref context);
    }

    public void SetActive(bool active)
    {
        if (_handle is null || _handle.IsInvalid || _active == active)
        {
            return;
        }

        if (active)
        {
            PowerSetRequest(_handle, POWER_REQUEST_TYPE.PowerRequestSystemRequired);
        }
        else
        {
            PowerClearRequest(_handle, POWER_REQUEST_TYPE.PowerRequestSystemRequired);
        }

        _active = active;
    }

    public void Dispose()
    {
        SetActive(false);
        _handle?.Dispose();
        if (_reason != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_reason);
        }
    }

    private const uint POWER_REQUEST_CONTEXT_VERSION = 0;
    private const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

    private enum POWER_REQUEST_TYPE
    {
        PowerRequestDisplayRequired,
        PowerRequestSystemRequired,
        PowerRequestAwayModeRequired,
        PowerRequestExecutionRequired,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        public IntPtr Reason;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle PowerCreateRequest(ref REASON_CONTEXT context);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerSetRequest(SafeFileHandle powerRequest, POWER_REQUEST_TYPE requestType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerClearRequest(SafeFileHandle powerRequest, POWER_REQUEST_TYPE requestType);
}
