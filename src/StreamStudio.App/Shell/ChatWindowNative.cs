using System.Runtime.InteropServices;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>A whole screen in screen pixels, with its scaling (1.5 for 150%).</summary>
internal sealed record ScreenInfo(ScreenBounds Bounds, double Scale, bool Primary);

/// <summary>What Windows said when the chat window asked to be left out of screen captures.</summary>
/// <param name="Asked">SetWindowDisplayAffinity succeeded.</param>
/// <param name="Error">Its error code when it didn't.</param>
/// <param name="ReadBack">What GetWindowDisplayAffinity reports afterwards (0x11 means left out of captures).</param>
internal sealed record CaptureExclusion(bool Asked, int Error, uint ReadBack)
{
    public bool KeptOut => ReadBack == ChatWindowNative.WdaExcludeFromCapture;
}

/// <summary>How many times Windows was kept from making a window the active one, or from giving it the keyboard.</summary>
internal sealed class ActivationRefusals
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Add() => Interlocked.Increment(ref _count);
}

/// <summary>
/// The Windows calls behind the chat window over a game: it never takes the keyboard from the game, it isn't in Alt+Tab
/// or on the taskbar, and while it's locked clicks go through it. It's an ordinary window on top: nothing here touches
/// any other program.
/// </summary>
internal static unsafe partial class ChatWindowNative
{
    public const int GwlExStyle = -20;
    public const int WsExTransparent = 0x00000020;
    public const int WsExToolWindow = 0x00000080;
    public const int WsExAppWindow = 0x00040000;
    public const int WsExLayered = 0x00080000;
    public const int WsExNoActivate = 0x08000000;

    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public static readonly nint HwndTopmost = -1;

    public const int WmActivate = 0x0006;
    public const int WmMouseActivate = 0x0021;
    public const int WmWindowPosChanging = 0x0046;
    public const int WmStyleChanging = 0x007C;
    public const int WmDisplayChange = 0x007E;
    public const int MaNoActivate = 3;
    public const int WaInactive = 0;

    public const uint WdaNone = 0x00;
    public const uint WdaExcludeFromCapture = 0x11;

    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int SmSwapButton = 23;
    private const int MdtEffectiveDpi = 0;
    private const uint MonitorInfoPrimary = 1;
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

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    /// <summary>MONITORINFOEXW: <see cref="MonitorInfo"/> plus the screen's short name (\\.\DISPLAY1).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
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

    /// <summary>The extended style the chat window always has: no activation, no taskbar or Alt+Tab, see-through, and click-through only while locked.</summary>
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

    /// <summary>Puts the window at a spot and size in screen pixels, on top, without activating it.</summary>
    public static bool Place(nint hwnd, int left, int top, int width, int height) =>
        SetWindowPos(hwnd, HwndTopmost, left, top, width, height, SwpNoActivate);

    /// <summary>Moves the window without resizing, reordering or activating it.</summary>
    public static bool Move(nint hwnd, int left, int top) =>
        SetWindowPos(hwnd, 0, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

    /// <summary>Moves and resizes the window without reordering or activating it.</summary>
    public static bool MoveAndSize(nint hwnd, int left, int top, int width, int height) =>
        SetWindowPos(hwnd, 0, left, top, width, height, SwpNoZOrder | SwpNoActivate);

    public static NativeRect WindowRect(nint hwnd) => GetWindowRect(hwnd, out var rect) ? rect : default;

    public static NativePoint Cursor() => GetCursorPos(out var point) ? point : default;

    /// <summary>The window's scaling (1.5 for 150%).</summary>
    public static double Scale(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1;
    }

    /// <summary>The window's DPI (96 at 100%, 144 at 150%), or 0 when Windows can't say.</summary>
    public static uint Dpi(nint hwnd) => GetDpiForWindow(hwnd);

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
    /// True while the main mouse button is held down, wherever the mouse is. The window needs this because it never
    /// becomes the active window, so a button released over the game doesn't always reach it.
    /// </summary>
    public static bool IsPrimaryButtonDown()
    {
        var button = GetSystemMetrics(SmSwapButton) != 0 ? VkRButton : VkLButton;
        return (GetAsyncKeyState(button) & 0x8000) != 0;
    }

    /// <summary>
    /// Asks Windows to leave the window out of screen captures and screenshots, then reads back what it did. Windows 10
    /// before version 2004 would show an empty box in captures instead, which is worse, so there it doesn't ask.
    /// </summary>
    public static CaptureExclusion KeepOutOfCaptures(nint hwnd)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return new CaptureExclusion(false, 0, WdaNone);
        var asked = SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
        var error = asked ? 0 : Marshal.GetLastPInvokeError();
        var readBack = GetWindowDisplayAffinity(hwnd, out var affinity) ? affinity : uint.MaxValue;
        return new CaptureExclusion(asked, error, readBack);
    }

    public static bool AllowCaptures(nint hwnd) => SetWindowDisplayAffinity(hwnd, WdaNone);

    public static nint Foreground() => GetForegroundWindow();

    /// <summary>
    /// All screens, whole (not just the part the taskbar leaves), in screen pixels with their scaling, the main screen
    /// first. Read fresh each time, so a screen plugged in or rearranged since Stream Studio started is right.
    /// </summary>
    public static IReadOnlyList<ScreenInfo> Screens()
    {
        var monitors = new List<nint>();
        var handle = GCHandle.Alloc(monitors);
        try
        {
            EnumDisplayMonitors(0, 0, (nint)(delegate* unmanaged<nint, nint, NativeRect*, nint, int>)&CollectMonitor, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        var screens = new List<ScreenInfo>(monitors.Count);
        foreach (var monitor in monitors)
        {
            var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            if (!GetMonitorInfoW(monitor, ref info) || info.Monitor.Width <= 0 || info.Monitor.Height <= 0) continue;
            var scale = GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96.0 : 1;
            var bounds = new ScreenBounds(info.Monitor.Left, info.Monitor.Top, info.Monitor.Width, info.Monitor.Height);
            screens.Add(new ScreenInfo(bounds, scale, (info.Flags & MonitorInfoPrimary) != 0));
        }

        return screens.OrderByDescending(s => s.Primary).ToList();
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

    [UnmanagedCallersOnly]
    private static int CollectMonitor(nint monitor, nint hdc, NativeRect* clip, nint data)
    {
        try
        {
            if (GCHandle.FromIntPtr(data).Target is List<nint> monitors) monitors.Add(monitor);
            return 1;
        }
        catch
        {
            // Nothing may escape into Windows from here.
            return 0;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr64(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong32(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr64(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial int SetWindowLong32(nint hwnd, int index, int value);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint hdc, nint clip, nint callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoExW(nint monitor, MonitorInfoEx* info);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevicesW(char* device, uint deviceNumber, DisplayDevice* displayDevice, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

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
