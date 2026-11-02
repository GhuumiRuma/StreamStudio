using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StreamStudio.TestGame;

/// <summary>
/// Fills a window with one colour using Direct3D 11 and presents it at a steady frame rate, so the built-in engine's
/// game capture has a real Direct3D game to hook. The window sits far off screen, never takes focus and has no taskbar
/// button. Prints "ready ..." once the first frame is presented, then stops after --seconds, when its window is
/// closed, or (with --exit-with-input) when standard input closes, which happens as soon as the test that started it
/// ends, even if that test is killed.
/// </summary>
internal static unsafe partial class Program
{
    private const string Usage = "Usage: StreamStudio.TestGame --class NAME [--title TEXT] [--color RRGGBB] [--size WxH] [--fps N] [--seconds N] [--at X,Y] [--exit-with-input]";

    private const uint WsPopup = 0x80000000;
    private const uint WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4;
    private const uint PmRemove = 0x0001;
    private const uint WmDestroy = 0x0002;
    private const uint WmQuit = 0x0012;
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;
    private const nint DpiAwarenessPerMonitorV2 = -4;

    private const int D3DDriverTypeHardware = 1;
    private const uint D3D11SdkVersion = 7;
    private const uint DxgiFormatB8G8R8A8Unorm = 87;
    private const uint DxgiUsageRenderTargetOutput = 0x20;
    private const uint DxgiSwapEffectFlipDiscard = 4;
    private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);

    // IUnknown::Release, IDXGISwapChain::Present and GetBuffer, ID3D11Device::CreateRenderTargetView and
    // ID3D11DeviceContext::ClearRenderTargetView, by their places in the COM vtables.
    private const int ReleaseSlot = 2;
    private const int PresentSlot = 8;
    private const int GetBufferSlot = 9;
    private const int CreateRenderTargetViewSlot = 9;
    private const int ClearRenderTargetViewSlot = 50;

    private static readonly Guid Texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private static volatile bool s_stop;

    private static int Main(string[] args)
    {
        if (!Options.TryParse(args, out var options, out var problem))
        {
            Console.Error.WriteLine(problem);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        _ = SetProcessDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        var (window, owner) = CreateGameWindow(options);
        if (window == 0)
        {
            Console.Error.WriteLine($"The window couldn't be created (error {Marshal.GetLastPInvokeError()}).");
            return 3;
        }

        try
        {
            return Run(window, options);
        }
        finally
        {
            _ = DestroyWindow(window);
            if (owner != 0)
            {
                _ = DestroyWindow(owner);
            }
        }
    }

    private static int Run(nint window, Options options)
    {
        var description = new SwapChainDescription
        {
            Width = (uint)options.Width,
            Height = (uint)options.Height,
            RefreshNumerator = (uint)options.Fps,
            RefreshDenominator = 1,
            Format = DxgiFormatB8G8R8A8Unorm,
            SampleCount = 1,
            BufferUsage = DxgiUsageRenderTargetOutput,
            BufferCount = 2,
            OutputWindow = window,
            Windowed = 1,
            SwapEffect = DxgiSwapEffectFlipDiscard,
        };

        nint swapChain = 0, device = 0, context = 0, target = 0;
        int level;
        var hr = D3D11CreateDeviceAndSwapChain(0, D3DDriverTypeHardware, 0, 0, null, 0, D3D11SdkVersion, &description, &swapChain, &device, &level, &context);
        if (hr < 0)
        {
            Console.Error.WriteLine($"Direct3D 11 couldn't start (0x{hr:X8}).");
            return 4;
        }

        // A high-resolution timer keeps the frame rate steady; older Windows falls back to a normal one.
        var timer = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        if (timer == 0)
        {
            timer = CreateWaitableTimerExW(0, null, 0, TimerAllAccess);
        }

        try
        {
            hr = CreateTarget(swapChain, device, &target);
            if (hr < 0)
            {
                Console.Error.WriteLine($"The window's picture couldn't be set up (0x{hr:X8}).");
                return 4;
            }

            if (options.ExitWithInput)
            {
                WatchInput();
            }

            return Loop(window, swapChain, context, target, timer, options);
        }
        finally
        {
            if (timer != 0)
            {
                _ = CloseHandle(timer);
            }

            Release(target);
            Release(context);
            Release(device);
            Release(swapChain);
        }
    }

    private static int Loop(nint window, nint swapChain, nint context, nint target, nint timer, Options options)
    {
        float* colour = stackalloc float[4] { options.Red, options.Green, options.Blue, 1f };
        var frameTicks = Stopwatch.Frequency / options.Fps;
        var start = Stopwatch.GetTimestamp();
        var stopAt = start + (options.Seconds * Stopwatch.Frequency);
        var next = start;
        long frames = 0;
        Message message;
        while (!s_stop)
        {
            // Pumping messages every frame also lets game capture's compatible hook (SetWindowsHookEx) load.
            while (PeekMessageW(&message, 0, 0, 0, PmRemove) != 0)
            {
                if (message.Id == WmQuit)
                {
                    s_stop = true;
                    break;
                }

                _ = TranslateMessage(&message);
                _ = DispatchMessageW(&message);
            }

            if (s_stop)
            {
                break;
            }

            ClearRenderTargetView(context, target, colour);
            var hr = Present(swapChain);
            if (hr is DxgiErrorDeviceRemoved or DxgiErrorDeviceReset)
            {
                Console.Error.WriteLine($"The graphics card stopped the test game (0x{hr:X8}).");
                return 5;
            }

            if (frames++ == 0)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ready pid={Environment.ProcessId} bits={(Environment.Is64BitProcess ? 64 : 32)} exe={Path.GetFileName(Environment.ProcessPath)} window=0x{window:X} size={options.Width}x{options.Height}"));
                Console.Out.Flush();
            }

            var now = Stopwatch.GetTimestamp();
            if (now >= stopAt)
            {
                break;
            }

            next = Math.Max(next + frameTicks, now);
            WaitUntil(timer, next);
        }

        var seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"done frames={frames} fps={frames / Math.Max(seconds, 0.001):0.0}"));
        return 0;
    }

    private static void WaitUntil(nint timer, long timestamp)
    {
        var remaining = timestamp - Stopwatch.GetTimestamp();
        if (remaining <= 0)
        {
            return;
        }

        // A negative due time is relative, in 100-nanosecond units.
        var due = -(long)(remaining * (10_000_000.0 / Stopwatch.Frequency));
        if (timer != 0 && SetWaitableTimer(timer, &due, 0, 0, 0, 0) != 0)
        {
            _ = WaitForSingleObject(timer, Infinite);
        }
        else
        {
            Thread.Sleep(TimeSpan.FromTicks(-due));
        }
    }

    private static void WatchInput()
    {
        var watcher = new Thread(() =>
        {
            try
            {
                using var input = Console.OpenStandardInput();
                var buffer = new byte[64];
                while (input.Read(buffer, 0, buffer.Length) > 0)
                {
                }
            }
            catch (IOException)
            {
            }

            s_stop = true;
        })
        {
            IsBackground = true,
            Name = "Input watcher",
        };
        watcher.Start();
    }

    private static (nint Window, nint Owner) CreateGameWindow(Options options)
    {
        var instance = GetModuleHandleW(null);
        fixed (char* className = options.ClassName)
        fixed (char* title = options.Title)
        fixed (char* staticClass = "STATIC")
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                WindowProcedure = &WindowProcedure,
                Instance = instance,
                ClassName = className,
            };
            if (RegisterClassExW(&windowClass) == 0)
            {
                return (0, 0);
            }

            // A hidden owner keeps the window off the taskbar. A tool window would do that too, but game capture
            // skips tool windows, like it skips hidden and child windows.
            var owner = CreateWindowExW(0, staticClass, null, 0, 0, 0, 0, 0, 0, 0, instance, null);
            var window = CreateWindowExW(WsExNoActivate, className, title, WsPopup, options.X, options.Y, options.Width, options.Height, owner, 0, instance, null);
            if (window != 0)
            {
                _ = ShowWindow(window, SwShowNoActivate);
            }

            return (window, owner);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == WmDestroy)
        {
            PostQuitMessage(0);
            return 0;
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static int CreateTarget(nint swapChain, nint device, nint* target)
    {
        nint buffer = 0;
        var id = Texture2DId;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(swapChain, GetBufferSlot))(swapChain, 0, &id, &buffer);
        if (hr < 0)
        {
            return hr;
        }

        hr = ((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)Slot(device, CreateRenderTargetViewSlot))(device, buffer, null, target);
        Release(buffer);
        return hr;
    }

    private static int Present(nint swapChain) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(swapChain, PresentSlot))(swapChain, 0, 0);

    private static void ClearRenderTargetView(nint context, nint target, float* colour) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Slot(context, ClearRenderTargetViewSlot))(context, target, colour);

    private static void Release(nint unknown)
    {
        if (unknown != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(unknown, ReleaseSlot))(unknown);
        }
    }

    private static void* Slot(nint unknown, int index) => (*(void***)unknown)[index];

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapChainDescription
    {
        public uint Width;
        public uint Height;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint Format;
        public uint ScanlineOrdering;
        public uint Scaling;
        public uint SampleCount;
        public uint SampleQuality;
        public uint BufferUsage;
        public uint BufferCount;
        public nint OutputWindow;
        public int Windowed;
        public uint SwapEffect;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> WindowProcedure;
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
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDeviceAndSwapChain(nint adapter, int driverType, nint software, uint flags, int* featureLevels, uint featureLevelCount, uint sdkVersion, SwapChainDescription* description, nint* swapChain, nint* device, int* featureLevel, nint* immediateContext);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, void* parameter);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(nint window, int command);

    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial int PeekMessageW(Message* message, nint window, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(Message* message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(Message* message);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll")]
    private static partial int SetProcessDpiAwarenessContext(nint context);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(char* moduleName);

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateWaitableTimerExW(nint attributes, char* name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    private static partial int SetWaitableTimer(nint timer, long* dueTime, int period, nint completion, nint argument, int resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);
}

/// <summary>The test game's command line.</summary>
internal sealed record Options(string ClassName, string Title, float Red, float Green, float Blue, int Width, int Height, int Fps, int Seconds, int X, int Y, bool ExitWithInput)
{
    public static bool TryParse(string[] args, [NotNullWhen(true)] out Options? options, out string problem)
    {
        options = null;
        string? className = null;
        var title = "Stream Studio test game";
        var colour = 0xFF00FF;
        int width = 320, height = 180, fps = 60, seconds = 120, x = -20000, y = -20000;
        var exitWithInput = false;
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (name == "--exit-with-input")
            {
                exitWithInput = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                problem = $"{name} needs a value.";
                return false;
            }

            var value = args[++i];
            var ok = name switch
            {
                "--class" => (className = value).Length is > 0 and <= 200,
                "--title" => (title = value).Length <= 200,
                "--color" => value.Length == 6 && int.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out colour),
                "--size" => TryPair(value, 'x', out width, out height) && width is >= 16 and <= 7680 && height is >= 16 and <= 4320,
                "--fps" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out fps) && fps is >= 1 and <= 240,
                "--seconds" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds is >= 1 and <= 3600,
                "--at" => TryPair(value, ',', out x, out y),
                _ => false,
            };
            if (!ok)
            {
                problem = $"{name} {value} isn't something the test game understands.";
                return false;
            }
        }

        if (string.IsNullOrEmpty(className))
        {
            problem = "--class is needed, so the test can find the window.";
            return false;
        }

        options = new Options(className, title, ((colour >> 16) & 0xFF) / 255f, ((colour >> 8) & 0xFF) / 255f, (colour & 0xFF) / 255f, width, height, fps, seconds, x, y, exitWithInput);
        problem = string.Empty;
        return true;
    }

    private static bool TryPair(string value, char separator, out int first, out int second)
    {
        first = second = 0;
        var parts = value.Split(separator);
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out first)
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out second);
    }
}
