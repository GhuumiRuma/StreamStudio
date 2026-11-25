using System.ComponentModel;
using System.Runtime.InteropServices;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>The Win32 calls the quit-paths test needs: a desktop of its own, starting programs on it, and its windows.</summary>
internal static unsafe partial class E2ENative
{
    // Everything except DESKTOP_SWITCHDESKTOP: the test never shows its desktop.
    public const uint DesktopAccess = 0x000F00FF;
    public const uint CreateSuspended = 0x00000004;
    public const uint CreateUnicodeEnvironment = 0x00000400;
    public const uint BelowNormalPriorityClass = 0x00004000;
    public const uint CreateNoWindow = 0x08000000;

    public const uint WmClose = 0x0010;
    public const uint WmQueryEndSession = 0x0011;
    public const uint WmEndSession = 0x0016;
    public const uint WmSysKeyDown = 0x0104;
    public const uint WmSysKeyUp = 0x0105;
    public const uint WmSysCommand = 0x0112;
    public const nint ScClose = 0xF060;
    public const nint ScMinimize = 0xF020;
    public const nint VkF4 = 0x73;

    // Keys the recorder window test presses, as the keyboard sends them.
    public const uint WmSetFocus = 0x0007;
    public const uint WmKeyDown = 0x0100;
    public const uint WmKeyUp = 0x0101;
    public const uint WmChar = 0x0102;
    public const nint VkTab = 0x09;
    public const nint VkReturn = 0x0D;
    public const nint VkEscape = 0x1B;
    public const nint VkSpace = 0x20;

    // What a window answers when a click is about to make it the active window (WM_MOUSEACTIVATE).
    public const uint WmMouseActivate = 0x0021;
    public const nint MaActivate = 1;
    public const nint MaNoActivate = 3;
    private const int HitTestClient = 1;
    private const int WmLeftButtonDown = 0x0201;
    private const uint MapVkToScanCode = 0;
    public static readonly nint EndSessionLogoff = unchecked((nint)0x80000000L);
    public const uint SmtoAbortIfHung = 0x0002;
    private const uint GwOwner = 4;
    private const int UoiName = 2;

    // Extended window styles the chat window test looks at.
    public const long WsExTopmost = 0x00000008;
    public const long WsExTransparent = 0x00000020;
    public const long WsExToolWindow = 0x00000080;
    public const long WsExAppWindow = 0x00040000;
    public const long WsExLayered = 0x00080000;
    public const long WsExNoActivate = 0x08000000;

    // Window styles the camera window test looks at.
    public const long WsChild = 0x40000000;
    public const long WsCaption = 0x00C00000;
    public const long WsSysMenu = 0x00080000;
    public const long WsThickFrame = 0x00040000;
    public const long WsMinimizeBox = 0x00020000;
    public const long WsMaximizeBox = 0x00010000;

    /// <summary>DWM_CLOAKED_APP: the app itself hid the window from the screen, captures and the taskbar.</summary>
    public const uint CloakedByApp = 0x1;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint DwmwaCloaked = 14;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint GaRoot = 2;
    private const uint DibRgbColors = 0;
    private const uint SrcCopy = 0x00CC0020;
    private const uint PwClientOnly = 0x1;
    private static readonly nint DpiAwarenessPerMonitorV2 = -4;
    private static readonly nint HwndTopmost = -1;
    private static readonly nint HwndNoTopmost = -2;

    /// <summary>A rectangle in screen pixels.</summary>
    public readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public int CentreX => Left + (Width / 2);
        public int CentreY => Top + (Height / 2);
        public bool Contains(Box inner) => inner.Left >= Left && inner.Top >= Top && inner.Right <= Right && inner.Bottom <= Bottom;
        public override string ToString() => $"{Width}x{Height} at ({Left},{Top})";
    }

    /// <summary>A whole screen in screen pixels, with its DPI (96 at 100%, 144 at 150%, 0 when Windows can't say).</summary>
    public sealed record ScreenDpi(Box Box, uint Dpi)
    {
        public override string ToString() => $"{Box} at {Dpi} dpi";
    }

    /// <summary>Runs <paramref name="query"/> in real screen pixels (per-monitor DPI aware), however the test process is set up.</summary>
    public static T InScreenPixels<T>(Func<T> query)
    {
        var old = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            return query();
        }
        finally
        {
            if (old != 0) SetThreadDpiAwarenessContext(old);
        }
    }

    public static long ExStyle(nint window) => GetWindowLongPtrW(window, GwlExStyle);

    public static long Style(nint window) => GetWindowLongPtrW(window, GwlStyle);

    public static bool IsMinimized(nint window) => IsIconic(window);

    /// <summary>Why the window is hidden from the screen and captures (DWMWA_CLOAKED, see <see cref="CloakedByApp"/>): 0 when it isn't, null when Windows can't say.</summary>
    public static uint? Cloaked(nint window)
    {
        uint reason;
        return DwmGetWindowAttribute(window, DwmwaCloaked, &reason, sizeof(uint)) == 0 ? reason : null;
    }

    public static Box WindowBox(nint window) => GetWindowRect(window, out var rect) ? rect.ToBox() : default;

    /// <summary>The whole screen the window is on (mostly).</summary>
    public static Box ScreenOf(nint window) => MonitorBox(MonitorFromWindow(window, MonitorDefaultToNearest));

    /// <summary>The main screen.</summary>
    public static Box MainScreen() => MonitorBox(MonitorFromPoint(default, MonitorDefaultToPrimary));

    /// <summary>The window a click at this point would go to.</summary>
    public static nint WindowAt(int x, int y) => WindowFromPoint(new NativePoint { X = x, Y = y });

    /// <summary>The top-level window <paramref name="window"/> is part of (itself when it's one), or 0.</summary>
    public static nint RootOf(nint window) => window == 0 ? 0 : GetAncestor(window, GaRoot);

    /// <summary>
    /// Puts a window in front of the others that aren't always on top, without activating, moving or sizing it. It's
    /// always on top for a moment, because Windows ignores a plain "put in front" unless the window's app is allowed to
    /// come to the front.
    /// </summary>
    public static bool LiftToFront(nint window) =>
        SetWindowPos(window, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate)
        && SetWindowPos(window, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    /// <summary>Every screen, with its DPI.</summary>
    public static List<ScreenDpi> Screens()
    {
        var monitors = new List<nint>();
        var gc = GCHandle.Alloc(monitors);
        try
        {
            EnumDisplayMonitors(0, 0, &CollectMonitor, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        return monitors.Select(monitor => new ScreenDpi(MonitorBox(monitor), MonitorDpi(monitor))).ToList();
    }

    /// <summary>How much bigger than 96 dpi the main screen draws, or 1 when Windows can't say.</summary>
    public static double MainScreenScale()
    {
        var main = InScreenPixels(MainScreen);
        var dpi = InScreenPixels(Screens).FirstOrDefault(s => s.Box == main)?.Dpi ?? 0;
        return dpi == 0 ? 1 : dpi / 96.0;
    }

    /// <summary>The DPI of the screen the window is (mostly) on, or 0 when Windows can't say.</summary>
    public static uint ScreenDpiOf(nint window) => MonitorDpi(MonitorFromWindow(window, MonitorDefaultToNearest));

    /// <summary>
    /// Moves a window, and sizes it too unless <paramref name="width"/> or <paramref name="height"/> is 0, without
    /// activating it or changing its place in front of or behind other windows.
    /// </summary>
    public static bool MoveWindow(nint window, int x, int y, int width = 0, int height = 0) =>
        SetWindowPos(window, 0, x, y, width, height, SwpNoZOrder | SwpNoActivate | (width <= 0 || height <= 0 ? SwpNoSize : 0));

    /// <summary>WDA_EXCLUDEFROMCAPTURE: the window is left out of screen captures and screenshots.</summary>
    public const uint WdaExcludeFromCapture = 0x11;

    /// <summary>How the window shows in screen captures (<see cref="WdaExcludeFromCapture"/> when it's left out), or null when Windows can't say.</summary>
    public static uint? DisplayAffinity(nint window) => GetWindowDisplayAffinity(window, out var affinity) ? affinity : null;

    /// <summary>The size of a window's inside, without its title bar and borders.</summary>
    public static (int Width, int Height) ClientSize(nint window) =>
        GetClientRect(window, out var rect) ? (rect.Right - rect.Left, rect.Bottom - rect.Top) : (0, 0);

    /// <summary>How <see cref="ClientPixels"/> gets a window's picture.</summary>
    public enum PictureWay
    {
        /// <summary>Copies what the window painted from its own surface, as window capture does in OBS and TikTok LIVE Studio (BitBlt).</summary>
        Copy,

        /// <summary>Asks the window to draw itself into the test's memory (PrintWindow, which sends it WM_PRINTCLIENT).</summary>
        Print,
    }

    /// <summary>
    /// A window's inside as top-down BGRA pixels, 4 bytes each, or null when Windows couldn't get it. Call it from a
    /// thread on the window's desktop.
    /// </summary>
    public static byte[]? ClientPixels(nint window, PictureWay way, out int width, out int height)
    {
        (width, height) = ClientSize(window);
        if (width <= 0 || height <= 0) return null;
        var windowDc = way == PictureWay.Copy ? GetDC(window) : 0;
        if (way == PictureWay.Copy && windowDc == 0) return null;
        try
        {
            var memory = CreateCompatibleDC(windowDc);
            if (memory == 0) return null;
            try
            {
                var header = new BitmapInfoHeader { Size = (uint)sizeof(BitmapInfoHeader), Width = width, Height = -height, Planes = 1, BitCount = 32 };
                void* bits;
                var bitmap = CreateDIBSection(memory, &header, DibRgbColors, &bits, 0, 0);
                if (bitmap == 0) return null;
                var old = SelectObject(memory, bitmap);
                try
                {
                    var done = way == PictureWay.Copy
                        ? BitBlt(memory, 0, 0, width, height, windowDc, 0, 0, SrcCopy)
                        : PrintWindow(window, memory, PwClientOnly);
                    if (!done || bits == null) return null;
                    GdiFlush();
                    var pixels = new byte[width * height * 4];
                    Marshal.Copy((nint)bits, pixels, 0, pixels.Length);
                    return pixels;
                }
                finally
                {
                    SelectObject(memory, old);
                    DeleteObject(bitmap);
                }
            }
            finally
            {
                DeleteDC(memory);
            }
        }
        finally
        {
            if (windowDc != 0) ReleaseDC(window, windowDc);
        }
    }

    private static uint MonitorDpi(nint monitor) =>
        monitor != 0 && GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpi, out _) == 0 ? dpi : 0;

    private static Box MonitorBox(nint monitor)
    {
        var info = default(MonitorInfo);
        info.Size = (uint)sizeof(MonitorInfo);
        return monitor != 0 && GetMonitorInfoW(monitor, &info) ? info.Monitor.ToBox() : default;
    }

    public static string WindowStationName()
    {
        var station = GetProcessWindowStation();
        var buffer = stackalloc char[256];
        return station != 0 && GetUserObjectInformationW(station, UoiName, buffer, 512, out _) ? new string(buffer) : "WinSta0";
    }

    public static List<nint> DesktopWindows(nint desktop)
    {
        var list = new List<nint>();
        var gc = GCHandle.Alloc(list);
        try
        {
            EnumDesktopWindows(desktop, &Collect, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        return list;
    }

    public static int ProcessIdOf(nint window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return (int)pid;
    }

    public static string Title(nint window)
    {
        var buffer = stackalloc char[512];
        var length = GetWindowTextW(window, buffer, 512);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    public static string ClassName(nint window)
    {
        var buffer = stackalloc char[256];
        var length = GetClassNameW(window, buffer, 256);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    public static bool HasOwner(nint window) => GetWindow(window, GwOwner) != 0;

    /// <summary>
    /// A key pressed and let go, posted to a window the way the keyboard sends it (call it from a thread on the window's
    /// desktop). Posting never changes what Windows thinks Shift, Ctrl and Alt are doing, so a key is never part of a chord.
    /// </summary>
    public static bool PostKey(nint window, nint virtualKey)
    {
        var scanCode = (long)MapVirtualKeyW((uint)virtualKey, MapVkToScanCode) << 16;
        var down = 1L | scanCode;
        var up = down | (1L << 30) | (1L << 31);
        return PostMessageW(window, WmKeyDown, virtualKey, (nint)down) && PostMessageW(window, WmKeyUp, virtualKey, (nint)up);
    }

    /// <summary>Characters typed into the box a window has focused, as the keyboard sends them (call it from a thread on the window's desktop).</summary>
    public static bool PostText(nint window, string text)
    {
        foreach (var character in text)
        {
            if (!PostMessageW(window, WmChar, character, 1))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What a click on a window's inside would make of the window (<see cref="MaActivate"/> or <see cref="MaNoActivate"/>); null when it didn't answer (call it from a thread on the window's desktop).</summary>
    public static nint? MouseActivateAnswer(nint window)
    {
        var lParam = (nint)(HitTestClient | (WmLeftButtonDown << 16));
        return SendMessageTimeoutW(window, WmMouseActivate, window, lParam, SmtoAbortIfHung, 3000, out var answer) != 0 ? answer : null;
    }

    /// <summary>Which windows hold the keyboard: the foreground window, and the active and focused window of the thread that owns another.</summary>
    public readonly record struct InputOwners(nint Foreground, nint Active, nint Focus);

    /// <summary>Who holds the keyboard for the thread that owns <paramref name="window"/> (call it from a thread on the window's desktop).</summary>
    public static InputOwners InputOwnersOf(nint window)
    {
        var info = default(GuiThreadInfo);
        info.Size = (uint)sizeof(GuiThreadInfo);
        var found = GetGUIThreadInfo(GetWindowThreadProcessId(window, out _), &info);
        return new InputOwners(GetForegroundWindow(), found ? info.Active : 0, found ? info.Focus : 0);
    }

    /// <summary>Starts a program suspended on <paramref name="desktop"/>; the caller puts it in a job and then resumes it.</summary>
    public static (int ProcessId, nint Process, nint Thread) StartSuspended(string exe, string commandLine, string workingDirectory, string desktop, string environment, uint extraFlags)
    {
        var startup = default(StartupInfo);
        startup.Size = sizeof(StartupInfo);
        var info = default(ProcessInformation);
        var line = (commandLine + '\0').ToCharArray();
        fixed (char* exePtr = exe)
        fixed (char* linePtr = line)
        fixed (char* dirPtr = workingDirectory)
        fixed (char* deskPtr = desktop)
        fixed (char* envPtr = environment)
        {
            startup.Desktop = deskPtr;
            if (CreateProcessW(exePtr, linePtr, 0, 0, 0, CreateSuspended | CreateUnicodeEnvironment | BelowNormalPriorityClass | extraFlags, envPtr, dirPtr, &startup, &info) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Couldn't start {exe}");
            }
        }

        return (info.ProcessId, info.Process, info.Thread);
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint handle, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(handle);
        return 1;
    }

    [UnmanagedCallersOnly]
    private static int CollectMonitor(nint monitor, nint hdc, nint clip, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(monitor);
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public char* Desktop;
        public nint Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public nint Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;

        public readonly Box ToBox() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public NativeRect CaretRect;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint thread, GuiThreadInfo* info);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out NativeRect rect);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint window, nint dc, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, BitmapInfoHeader* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint item);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint item);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint hdc, nint clip, delegate* unmanaged<nint, nint, nint, nint, int> callback, nint state);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [LibraryImport("user32.dll", EntryPoint = "CreateDesktopW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateDesktop(string name, nint device, nint devMode, uint flags, uint access, nint security);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseDesktop(nint desktop);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetThreadDesktop(nint desktop);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDesktopWindows(nint desktop, delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowEnabled(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(nint window, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial int GetClassNameW(nint window, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, void* value, uint size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);

    [LibraryImport("user32.dll")]
    private static partial nint GetProcessWindowStation();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetUserObjectInformationW(nint handle, int index, void* info, uint length, out uint needed);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int CreateProcessW(char* application, char* commandLine, nint processAttributes, nint threadAttributes, int inheritHandles, uint flags, char* environment, char* directory, StartupInfo* startup, ProcessInformation* info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint ResumeThread(nint thread);

    // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX: programs started by the test inherit it,
    // so a crash is reported by the test instead of a Windows Error Reporting window.
    public const uint QuietErrorMode = 0x0001 | 0x0002 | 0x8000;

    [LibraryImport("kernel32.dll")]
    public static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);
}
