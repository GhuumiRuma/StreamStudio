using System.Runtime.InteropServices;

namespace StreamStudio.App.Shell;

/// <summary>How many times Windows was kept from making a window the active one, or from giving it the keyboard.</summary>
internal sealed class ActivationRefusals
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Add() => Interlocked.Increment(ref _count);
}

/// <summary>
/// The Windows calls behind the windows over a game (the chat window and the pop-out soundboard): they never take the
/// keyboard from the game, they aren't in Alt+Tab or on the taskbar, and while the chat window is locked clicks go
/// through it. Each is an ordinary window on top: nothing here touches any other program. The calls Stream Studio's
/// other windows use too are in <see cref="User32"/>.
/// </summary>
internal static unsafe partial class ChatWindowNative
{
    public const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;

    public const int WmActivate = 0x0006;
    public const int WmWindowPosChanging = 0x0046;
    public const int WmStyleChanging = 0x007C;
    public const int WmDisplayChange = 0x007E;
    public const int WaInactive = 0;

    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNearest = 2;
    private const uint EddGetDeviceInterfaceName = 1;
    private const int DeviceNameLength = 32;
    private const int DeviceTextLength = 128;
    private const int WhCbt = 5;
    private const int HcbtActivate = 5;
    private const int HcbtSetFocus = 9;

    /// <summary>This thread's hook from <see cref="RefuseActivation"/>, while a window on it needs one.</summary>
    [ThreadStatic]
    private static nint t_activationHook;

    /// <summary>The windows on this thread that are kept from becoming active, with how many times each was.</summary>
    [ThreadStatic]
    private static Dictionary<nint, ActivationRefusals>? t_refused;

    /// <summary>MONITORINFOEXW: a screen's whole and work areas and flags, plus its short name (\\.\DISPLAY1).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public User32.NativeRect Monitor;
        public User32.NativeRect Work;
        public uint Flags;
        public fixed char Device[DeviceNameLength];
    }

    /// <summary>DISPLAY_DEVICEW (840 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayDevice
    {
        public uint Size;
        public fixed char DeviceName[DeviceNameLength];
        public fixed char DeviceString[DeviceTextLength];
        public uint StateFlags;
        public fixed char DeviceId[DeviceTextLength];
        public fixed char DeviceKey[DeviceTextLength];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public nint Hwnd;
        public nint InsertAfter;
        public int X;
        public int Y;
        public int Cx;
        public int Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StyleStruct
    {
        public uint Old;
        public uint New;
    }

    /// <summary>The extended style a window over a game always has: no activation, no taskbar or Alt+Tab, see-through, and click-through only while locked.</summary>
    public static int WantedExStyle(int current, bool locked)
    {
        var style = (current | WsExToolWindow | WsExNoActivate | WsExLayered) & ~WsExAppWindow;
        return locked ? style | WsExTransparent : style & ~WsExTransparent;
    }

    public static int GetExStyle(nint hwnd) =>
        IntPtr.Size == 8 ? unchecked((int)GetWindowLongPtr64(hwnd, GwlExStyle)) : GetWindowLong32(hwnd, GwlExStyle);

    public static void SetExStyle(nint hwnd, int style)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hwnd, GwlExStyle, style);
        }
        else
        {
            SetWindowLong32(hwnd, GwlExStyle, style);
        }
    }

    /// <summary>In WM_WINDOWPOSCHANGING: whatever moves, sizes or reorders the window, it isn't activated by it.</summary>
    public static void AddNoActivate(nint windowPos) => ((WindowPos*)windowPos)->Flags |= SwpNoActivate;

    /// <summary>In WM_STYLECHANGING for the extended style: the window keeps the bits it needs, whoever changes its style.</summary>
    public static void KeepExStyle(nint styleStruct, bool locked)
    {
        var style = (StyleStruct*)styleStruct;
        style->New = unchecked((uint)WantedExStyle(unchecked((int)style->New), locked));
    }

    /// <summary>
    /// Keeps Windows from making <paramref name="hwnd"/> the active window or giving it the keyboard, even within
    /// Stream Studio, until <see cref="EndRefusingActivation"/>. WS_EX_NOACTIVATE alone doesn't: when the window moves
    /// onto a screen with other scaling, WPF resizes it for that screen with a call that makes it the active window
    /// within Stream Studio. A hook on this thread only says no: no DLL, and nothing in any other program. Call it on
    /// the window's thread.
    /// </summary>
    /// <returns>The count of refusals, or null (with Windows' error code) when the hook couldn't be set.</returns>
    public static ActivationRefusals? RefuseActivation(nint hwnd, out int error)
    {
        error = 0;
        var refused = t_refused ??= new Dictionary<nint, ActivationRefusals>();
        if (refused.TryGetValue(hwnd, out var existing)) return existing;
        if (t_activationHook == 0)
        {
            var hook = SetWindowsHookEx(WhCbt, (nint)(delegate* unmanaged<int, nint, nint, nint>)&RefuseIfKept, 0, GetCurrentThreadId());
            if (hook == 0)
            {
                error = Marshal.GetLastPInvokeError();
                return null;
            }

            t_activationHook = hook;
        }

        var refusals = new ActivationRefusals();
        refused.Add(hwnd, refusals);
        return refusals;
    }

    /// <summary>Stops refusing for <paramref name="hwnd"/>; the hook goes once no window on this thread needs it.</summary>
    public static void EndRefusingActivation(nint hwnd)
    {
        if (t_refused is not { } refused || !refused.Remove(hwnd) || refused.Count > 0 || t_activationHook == 0) return;
        UnhookWindowsHookEx(t_activationHook);
        t_activationHook = 0;
    }

    /// <summary>
    /// The names Windows gives the screen the window is mostly on, the two ways OBS's display capture saves its screen:
    /// the screen's device path first, then its short name (\\.\DISPLAY1). Empty when Windows can't say.
    /// </summary>
    public static IReadOnlyList<string> ScreenIds(nint hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == 0) return [];
        var info = new MonitorInfoEx { Size = (uint)sizeof(MonitorInfoEx) };
        if (!GetMonitorInfoExW(monitor, &info)) return [];
        var name = Text(info.Device, DeviceNameLength);
        if (name.Length == 0) return [];

        var ids = new List<string>(2);
        var device = new DisplayDevice { Size = (uint)sizeof(DisplayDevice) };
        if (EnumDisplayDevicesW(info.Device, 0, &device, EddGetDeviceInterfaceName))
        {
            var path = Text(device.DeviceId, DeviceTextLength);
            if (path.Length > 0) ids.Add(path);
        }

        ids.Add(name);
        return ids;
    }

    /// <summary>A string from a fixed buffer Windows filled, up to its end or the first NUL.</summary>
    private static string Text(char* text, int length)
    {
        var used = 0;
        while (used < length && text[used] != '\0') used++;
        return new string(text, 0, used);
    }

    /// <summary>
    /// Windows asks this thread's hook before it activates a window or gives it the keyboard; anything but 0 says no.
    /// It only ever says no for the windows <see cref="RefuseActivation"/> was asked about.
    /// </summary>
    [UnmanagedCallersOnly]
    private static nint RefuseIfKept(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code is HcbtActivate or HcbtSetFocus && t_refused is { } refused && refused.TryGetValue(wParam, out var refusals))
            {
                refusals.Add();
                return 1;
            }
        }
        catch
        {
            // Nothing may escape into Windows from here.
        }

        return CallNextHookEx(t_activationHook, code, wParam, lParam);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr64(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong32(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr64(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial int SetWindowLong32(nint hwnd, int index, int value);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoExW(nint monitor, MonitorInfoEx* info);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevicesW(char* device, uint deviceNumber, DisplayDevice* displayDevice, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(int hookId, nint hookProc, nint module, uint threadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
