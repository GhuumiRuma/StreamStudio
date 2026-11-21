using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace StreamStudio.App.Shell;

/// <summary>
/// The Windows calls behind the camera window (<see cref="CameraPopOutWindow"/>): a plain window of its own kind, with
/// the engine's frames drawn straight onto it. Its kind (<see cref="ClassName"/>) never changes, so an app capturing it
/// finds it again each time it opens; a WPF window's kind is new every time. Nothing here touches any other program.
/// </summary>
internal static unsafe partial class CameraWindowNative
{
    public const string ClassName = "StreamStudioCameraWindow";

    /// <summary>A title bar with a close button, and edges to resize it by. No minimize button: a minimized window gives captures no picture.</summary>
    public const uint WindowStyle = WsCaption | WsSysMenu | WsThickFrame;

    public const uint WmDestroy = 0x0002;
    public const uint WmMove = 0x0003;
    public const uint WmSize = 0x0005;
    public const uint WmPaint = 0x000F;
    public const uint WmClose = 0x0010;
    public const uint WmEraseBackground = 0x0014;
    public const uint WmGetMinMaxInfo = 0x0024;
    public const uint WmNcDestroy = 0x0082;
    public const uint WmSysCommand = 0x0112;
    public const uint WmSizing = 0x0214;
    public const uint WmEnterSizeMove = 0x0231;
    public const uint WmExitSizeMove = 0x0232;
    public const uint WmDpiChanged = 0x02E0;
    public const uint WmPrintClient = 0x0318;

    public const int SizeMinimized = 1;
    public const int ScMinimize = 0xF020;
    public const int ScMaximize = 0xF030;

    private const uint WsCaption = 0x00C00000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsThickFrame = 0x00040000;
    private const uint CsVRedraw = 0x0001;
    private const uint CsHRedraw = 0x0002;
    private const int ErrorClassAlreadyExists = 1410;
    private const int SwShowNoActivate = 4;
    private const int SwRestore = 9;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int BlackBrush = 4;
    private const int ColorOnColor = 3;
    private const int Halftone = 4;
    private const uint DibRgbColors = 0;
    private const uint SrcCopy = 0x00CC0020;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;
    private const int SmCxSmallIcon = 49;
    private const int SmCySmallIcon = 50;
    private const int IdcArrow = 32512;

    private static readonly nint HwndTopmost = -1;
    private static readonly nint HwndNoTopmost = -2;
    private static readonly object s_registerGate = new();
    private static bool s_registered;

    [StructLayout(LayoutKind.Sequential)]
    public struct MinMaxInfo
    {
        public ChatWindowNative.NativePoint Reserved;
        public ChatWindowNative.NativePoint MaxSize;
        public ChatWindowNative.NativePoint MaxPosition;
        public ChatWindowNative.NativePoint MinTrackSize;
        public ChatWindowNative.NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClassEx
    {
        public uint Size;
        public uint Style;
        public nint WindowProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PaintStruct
    {
        public nint Hdc;
        public int Erase;
        public ChatWindowNative.NativeRect Paint;
        public int Restore;
        public int IncUpdate;
        public fixed byte Reserved[32];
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

    /// <summary>
    /// Tells Windows about the camera window's kind, once per run, with <paramref name="windowProc"/> handling its
    /// messages. The background is left undrawn: every paint covers the whole window.
    /// </summary>
    public static void RegisterClass(nint windowProc)
    {
        lock (s_registerGate)
        {
            if (s_registered)
            {
                return;
            }

            var module = GetModuleHandleW(null);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "StreamStudio.ico");
            nint icon = 0;
            nint smallIcon = 0;
            if (File.Exists(iconPath))
            {
                fixed (char* path = iconPath)
                {
                    icon = LoadImageW(0, path, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
                    smallIcon = LoadImageW(0, path, ImageIcon, GetSystemMetrics(SmCxSmallIcon), GetSystemMetrics(SmCySmallIcon), LrLoadFromFile);
                }
            }

            fixed (char* className = ClassName)
            {
                var windowClass = new WindowClassEx
                {
                    Size = (uint)sizeof(WindowClassEx),
                    Style = CsHRedraw | CsVRedraw,
                    WindowProc = windowProc,
                    Instance = module,
                    Icon = icon,
                    Cursor = LoadCursorW(0, IdcArrow),
                    ClassName = className,
                    SmallIcon = smallIcon,
                };

                if (RegisterClassExW(&windowClass) == 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error != ErrorClassAlreadyExists)
                    {
                        throw new Win32Exception(error, "Windows didn't take the camera window's kind.");
                    }
                }
            }

            s_registered = true;
        }
    }

    /// <summary>Makes the window, hidden, at a spot and size in screen pixels.</summary>
    public static nint Create(string title, int left, int top, int width, int height)
    {
        nint hwnd;
        fixed (char* className = ClassName)
        fixed (char* text = title)
        {
            hwnd = CreateWindowExW(0, className, text, WindowStyle, left, top, width, height, 0, 0, GetModuleHandleW(null), 0);
        }

        if (hwnd == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Windows didn't make the camera window.");
        }

        return hwnd;
    }

    public static nint DefaultProc(nint hwnd, uint message, nint wParam, nint lParam) => DefWindowProcW(hwnd, message, wParam, lParam);

    public static void Destroy(nint hwnd) => DestroyWindow(hwnd);

    /// <summary>Shows the window in front of the others without taking the keyboard from the app she's in.</summary>
    public static void ShowInFront(nint hwnd)
    {
        ShowWindow(hwnd, SwShowNoActivate);
        LiftToFront(hwnd);
    }

    /// <summary>Brings the window back if it was minimized, and makes it the one in front.</summary>
    public static void BringToFront(nint hwnd)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        // Windows only lets Stream Studio switch to it while she's using Stream Studio; lifting it puts it in front anyway.
        SetForegroundWindow(hwnd);
        LiftToFront(hwnd);
    }

    /// <summary>
    /// Puts the window in front of the others that aren't always on top, without taking the keyboard. Windows ignores a
    /// plain "put in front" unless Stream Studio is allowed to come to the front, but not being always on top for a moment.
    /// </summary>
    private static void LiftToFront(nint hwnd)
    {
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        SetWindowPos(hwnd, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public static bool IsMinimized(nint hwnd) => IsIconic(hwnd);

    public static ChatWindowNative.NativeRect ClientRect(nint hwnd) => GetClientRect(hwnd, out var rect) ? rect : default;

    /// <summary>Asks Windows to paint the window again soon. Safe from any thread.</summary>
    public static void Invalidate(nint hwnd)
    {
        if (hwnd != 0)
        {
            InvalidateRect(hwnd, null, false);
        }
    }

    /// <summary>Starts a paint, in WM_PAINT: the window's drawing surface, or 0. Always end it with <see cref="EndPaint(nint, PaintStruct*)"/>.</summary>
    public static nint BeginPaint(nint hwnd, PaintStruct* paint) => BeginPaintNative(hwnd, paint);

    public static void EndPaint(nint hwnd, PaintStruct* paint) => EndPaintNative(hwnd, paint);

    public static void FillBlack(nint hdc, int left, int top, int right, int bottom)
    {
        if (right <= left || bottom <= top)
        {
            return;
        }

        var rect = new ChatWindowNative.NativeRect { Left = left, Top = top, Right = right, Bottom = bottom };
        FillRect(hdc, &rect, GetStockObject(BlackBrush));
    }

    /// <summary>
    /// Draws a top-down BGRA picture into a box of the window. Pixel for pixel, or bigger, it's a plain copy; only a
    /// smaller box gets the slower smoothing, and only for a moment, while she drags an edge.
    /// </summary>
    public static void DrawPicture(nint hdc, byte* bits, int width, int height, int stride, int left, int top, int boxWidth, int boxHeight)
    {
        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader),
            Width = stride / 4,
            Height = -height,
            Planes = 1,
            BitCount = 32,
        };

        var smaller = boxWidth < width || boxHeight < height;
        SetStretchBltMode(hdc, smaller ? Halftone : ColorOnColor);
        if (smaller)
        {
            SetBrushOrgEx(hdc, 0, 0, null);
        }

        StretchDIBits(hdc, left, top, boxWidth, boxHeight, 0, 0, width, height, bits, &header, DibRgbColors, SrcCopy);
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WindowClassEx* windowClass);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hwnd, out ChatWindowNative.NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InvalidateRect(nint hwnd, ChatWindowNative.NativeRect* rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [LibraryImport("user32.dll", EntryPoint = "BeginPaint")]
    private static partial nint BeginPaintNative(nint hwnd, PaintStruct* paint);

    [LibraryImport("user32.dll", EntryPoint = "EndPaint")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndPaintNative(nint hwnd, PaintStruct* paint);

    [LibraryImport("user32.dll")]
    private static partial int FillRect(nint hdc, ChatWindowNative.NativeRect* rect, nint brush);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static partial nint LoadCursorW(nint instance, nint cursorName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint LoadImageW(nint instance, char* name, uint type, int cx, int cy, uint load);

    [LibraryImport("gdi32.dll")]
    private static partial nint GetStockObject(int index);

    [LibraryImport("gdi32.dll")]
    private static partial int SetStretchBltMode(nint hdc, int mode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetBrushOrgEx(nint hdc, int x, int y, ChatWindowNative.NativePoint* previous);

    [LibraryImport("gdi32.dll")]
    private static partial int StretchDIBits(nint hdc, int xDest, int yDest, int destWidth, int destHeight, int xSource, int ySource, int sourceWidth, int sourceHeight, void* bits, BitmapInfoHeader* info, uint usage, uint rop);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandleW(char* moduleName);
}
