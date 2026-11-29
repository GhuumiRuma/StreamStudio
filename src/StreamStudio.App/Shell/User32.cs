using System.Runtime.InteropServices;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>A whole screen in screen pixels, with its scaling (1.5 for 150%).</summary>
internal sealed record ScreenInfo(ScreenBounds Bounds, double Scale, bool Primary);

/// <summary>What Windows said when a window asked to be left out of screen captures.</summary>
/// <param name="Asked">SetWindowDisplayAffinity succeeded.</param>
/// <param name="Error">Its error code when it didn't.</param>
/// <param name="ReadBack">What GetWindowDisplayAffinity reports afterwards (0x11 means left out of captures).</param>
internal sealed record CaptureExclusion(bool Asked, int Error, uint ReadBack)
{
    public bool KeptOut => ReadBack == User32.WdaExcludeFromCapture;
}

/// <summary>
/// The Windows calls Stream Studio's own windows share: where a window and the mouse are, moving and sizing a window
/// without activating it, the screens and their scaling, and leaving a window out of screen captures. Nothing here
/// touches any other program.
/// </summary>
internal static unsafe partial class User32
{
    public const int WmMouseActivate = 0x0021;
    public const int MaNoActivate = 3;
    public const uint WdaExcludeFromCapture = 0x11;

    private const uint WdaNone = 0x00;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int SmSwapButton = 23;
    private const int MdtEffectiveDpi = 0;
    private const uint MonitorInfoPrimary = 1;

    private static readonly nint HwndTopmost = -1;
    private static readonly nint HwndNoTopmost = -2;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;

        /// <summary>A saved place, rounded to whole screen pixels.</summary>
        public static NativeRect From(WindowPlacement placement)
        {
            var left = (int)Math.Round(placement.Left);
            var top = (int)Math.Round(placement.Top);
            return new NativeRect { Left = left, Top = top, Right = left + (int)Math.Round(placement.Width), Bottom = top + (int)Math.Round(placement.Height) };
        }

        public readonly WindowPlacement ToPlacement() => new() { Left = Left, Top = Top, Width = Width, Height = Height };

        /// <summary>Whether <paramref name="placement"/> is this place exactly.</summary>
        public readonly bool Matches(WindowPlacement? placement) =>
            placement is not null && placement.Left == Left && placement.Top == Top && placement.Width == Width && placement.Height == Height;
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

    /// <summary>Puts the window at a spot and size in screen pixels, on top, without activating it.</summary>
    public static bool Place(nint hwnd, NativeRect place) =>
        SetWindowPos(hwnd, HwndTopmost, place.Left, place.Top, place.Width, place.Height, SwpNoActivate);

    /// <summary>Moves the window without resizing, reordering or activating it.</summary>
    public static bool Move(nint hwnd, int left, int top) =>
        SetWindowPos(hwnd, 0, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

    /// <summary>Moves and resizes the window without reordering or activating it.</summary>
    public static bool MoveAndSize(nint hwnd, int left, int top, int width, int height) =>
        SetWindowPos(hwnd, 0, left, top, width, height, SwpNoZOrder | SwpNoActivate);

    /// <summary>Makes the window always on top, or not, without moving, sizing or activating it.</summary>
    public static bool SetTopmost(nint hwnd, bool topmost) =>
        SetWindowPos(hwnd, topmost ? HwndTopmost : HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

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
    /// True while the main mouse button is held down, wherever the mouse is. A window that never becomes the active
    /// window needs this, because a button released over the game doesn't always reach it.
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

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);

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

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
