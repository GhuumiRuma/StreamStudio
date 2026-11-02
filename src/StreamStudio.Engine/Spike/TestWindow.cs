using System.Diagnostics;
using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Spike;

/// <summary>
/// Spike only: a small magenta window for checking window capture (<c>--ss-testwindow=&lt;title&gt;</c>). It runs in
/// its own process because window capture never captures its own process. Windows doesn't draw windows that are
/// off-screen or on a screen that's asleep (Windows 10+ capture then gets a black picture), so it sits in the
/// bottom-right corner of the screen the check picked (<c>--ss-testwindow-at=x,y</c>, one it saw lit) for a few
/// seconds. It repaints 10 times a second (two shades of magenta) like a real app does. A grey "cover" window of
/// the same size starts hidden; the check shows it on top to capture the magenta window while it's covered, as a
/// browser usually is behind Stream Studio. Both are owned by a hidden window, which keeps them off the taskbar,
/// and are shown without being activated. The process closes when its parent exits (the check stops it sooner),
/// or after 5 minutes.
/// </summary>
internal static unsafe class TestWindow
{
    public const string ClassName = "StreamStudioSpikeWindow";
    public const string CoverClassName = "StreamStudioSpikeCover";
    private const string OwnerClassName = "StreamStudioSpikeOwner";
    public const int Width = 200;
    public const int Height = 150;

    /// <summary>COLORREFs (0x00BBGGRR).</summary>
    private const uint Magenta = 0x00FF00FF;
    private const uint MagentaDim = 0x00E600E6;
    private const uint Grey = 0x00808080;
    private const nuint RepaintTimerId = 1;
    private const uint RepaintMs = 100;
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);

    private static nint s_brush;
    private static nint s_dimBrush;
    private static bool s_dim;

    /// <summary>The cover window's title, for the test window titled <paramref name="title"/>.</summary>
    public static string CoverTitle(string title) => title + " (cover)";

    public static int Run(string title, int parentProcessId, (int X, int Y)? at)
    {
        var threadId = Win32.GetCurrentThreadId();
        StartQuitWatch(threadId, parentProcessId);

        var instance = Win32.GetModuleHandleW(null);
        s_brush = Win32.CreateSolidBrush(Magenta);
        s_dimBrush = Win32.CreateSolidBrush(MagentaDim);
        if (!Register(ClassName, s_brush, instance)
            || !Register(CoverClassName, Win32.CreateSolidBrush(Grey), instance)
            || !Register(OwnerClassName, 0, instance))
        {
            return 1;
        }

        var (x, y) = WorkArea(at) is { } work ? (work.Right - Width, work.Bottom - Height) : (0, 0);
        var owner = Win32.CreateWindowExW(0, OwnerClassName, title + " (owner)", Win32.WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
        var hwnd = Win32.CreateWindowExW(0, ClassName, title, Win32.WS_POPUP, x, y, Width, Height, owner, 0, instance, 0);
        var cover = Win32.CreateWindowExW(Win32.WS_EX_NOACTIVATE, CoverClassName, CoverTitle(title), Win32.WS_POPUP, x, y, Width, Height, owner, 0, instance, 0);
        if (owner == 0 || hwnd == 0 || cover == 0)
        {
            return 2;
        }

        Win32.SetTimer(hwnd, RepaintTimerId, RepaintMs, 0);
        Win32.SetWindowPos(hwnd, Win32.HWND_TOP, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

        Win32.MSG msg;
        while (Win32.GetMessageW(&msg, 0, 0, 0) > 0)
        {
            Win32.TranslateMessage(&msg);
            Win32.DispatchMessageW(&msg);
        }

        Win32.DestroyWindow(owner);
        return 0;
    }

    /// <summary>The work area (screen minus taskbar) of the screen containing <paramref name="at"/>, or of the main screen.</summary>
    private static Win32.RECT? WorkArea((int X, int Y)? at)
    {
        if (at is { } point)
        {
            var info = new Win32.MONITORINFO { cbSize = (uint)sizeof(Win32.MONITORINFO) };
            var monitor = Win32.MonitorFromPoint(new Win32.POINT { X = point.X, Y = point.Y }, Win32.MONITOR_DEFAULTTOPRIMARY);
            if (monitor != 0 && Win32.GetMonitorInfoW(monitor, &info))
            {
                return info.rcWork;
            }
        }

        Win32.RECT work;
        return Win32.SystemParametersInfoW(Win32.SPI_GETWORKAREA, 0, &work, 0) ? work : null;
    }

    private static bool Register(string className, nint brush, nint instance)
    {
        fixed (char* name = className)
        {
            var wc = new Win32.WNDCLASSEXW
            {
                cbSize = (uint)sizeof(Win32.WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = instance,
                hbrBackground = brush,
                lpszClassName = name,
            };
            return Win32.RegisterClassExW(&wc) != 0;
        }
    }

    private static void StartQuitWatch(uint threadId, int parentProcessId)
    {
        var thread = new Thread(() =>
        {
            try
            {
                using var parent = parentProcessId > 0 ? Process.GetProcessById(parentProcessId) : null;
                if (parent is null)
                {
                    Thread.Sleep(MaxLifetime);
                }
                else
                {
                    parent.WaitForExit(MaxLifetime);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The parent is already gone.
            }

            Win32.PostThreadMessageW(threadId, Win32.WM_QUIT, 0, 0);
        })
        {
            IsBackground = true,
            Name = "Parent watch",
        };
        thread.Start();
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32.WM_TIMER && (nuint)wParam == RepaintTimerId)
        {
            s_dim = !s_dim;
            Win32.SetClassLongPtrW(hwnd, Win32.GCLP_HBRBACKGROUND, s_dim ? s_dimBrush : s_brush);
            Win32.InvalidateRect(hwnd, null, erase: true);
            return 0;
        }

        if (msg == Win32.WM_DESTROY)
        {
            Win32.PostQuitMessage(0);
            return 0;
        }

        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
