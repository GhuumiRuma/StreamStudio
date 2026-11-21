using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Presentation.Camera;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.App.Shell;

/// <summary>
/// The camera window: a plain window showing the picture the engine draws into a <see cref="CameraFrameBuffer"/>,
/// for another app (TikTok LIVE Studio) to capture. It's on its own thread (<see cref="CameraWindowHost"/>), so a busy
/// main window never makes its picture stutter. It can't be minimized or maximized (a minimized window gives captures
/// no picture), never takes the keyboard when it opens, and its picture keeps its shape while she drags its edges.
/// Use it only on the thread that made it.
/// </summary>
internal sealed unsafe class CameraPopOutWindow
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    // The windows on this thread, by handle. Windows sends a few messages before CreateWindowExW returns the handle, so
    // the window being made claims the first handle it hasn't seen.
    [ThreadStatic] private static Dictionary<nint, CameraPopOutWindow>? t_windows;
    [ThreadStatic] private static CameraPopOutWindow? t_creating;

    private readonly IEngineFrameFeed _feed;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;
    private readonly EventHandler _feedChanged;
    private CameraFrameBuffer? _buffer;
    private byte[] _front = [];
    private byte[] _back = [];
    private PreviewFrame _frame;
    private bool _haveFrame;
    private uint _seen;

    // Read by pool threads to ask for a paint; 0 once it's going.
    private volatile nint _hwnd;
    private bool _ready;
    private bool _closing;
    private bool _destroyed;
    private bool _sizing;
    private bool _shapeToFrame;
    private int _borderWidth;
    private int _borderHeight;

    public CameraPopOutWindow(IEngineFrameFeed feed, ISettingsService settings, ILogger<CameraPopOutWindow> logger)
    {
        _feed = feed;
        _settings = settings;
        _logger = logger;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) => SavePlacement(_hwnd);
        _feedChanged = (_, _) => CameraWindowNative.Invalidate(_hwnd);
    }

    /// <summary>She pressed its close button (or Alt+F4). It stays open until it's closed with <see cref="Close"/>.</summary>
    public event EventHandler? CloseClicked;

    /// <summary>It went away without <see cref="Close"/> (Windows closed it). Raised afterwards, not while it goes.</summary>
    public event EventHandler? Closed;

    /// <summary>The window's handle while it's showing, or 0.</summary>
    public nint Handle => _hwnd;

    /// <summary>Pictures it has shown (for checks).</summary>
    public int FramesShown { get; private set; }

    /// <summary>
    /// Shows it where she left it, or in the middle of the main screen the first time, in front of the other windows but
    /// without taking the keyboard from the one she's in. Its picture starts once the engine has its memory.
    /// </summary>
    public void Open()
    {
        if (_hwnd != 0 || _closing)
        {
            return;
        }

        CameraWindowNative.RegisterClass((nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProc);
        _buffer = new CameraFrameBuffer();
        var slot = PreviewBufferLayout.SlotSize(CameraFrameBuffer.CapacityWidth, CameraFrameBuffer.CapacityHeight);
        _front = GC.AllocateUninitializedArray<byte>(slot);
        _back = GC.AllocateUninitializedArray<byte>(slot);

        var screens = ChatWindowNative.Screens();
        var bounds = screens.Select(s => s.Bounds).ToList();
        var scale = screens.Count > 0 ? screens[0].Scale : 1;
        var saved = _settings.Current.CameraWindow.Placement;
        _shapeToFrame = saved is null;
        var spot = Round(WindowPlacementMath.CameraWindow(saved, bounds, scale));

        nint hwnd;
        t_creating = this;
        try
        {
            hwnd = CameraWindowNative.Create(CameraWindowPresenter.WindowTitle, spot.Left, spot.Top, spot.Width, spot.Height);
        }
        finally
        {
            t_creating = null;
        }

        _hwnd = hwnd;
        MeasureBorders(hwnd);
        if (saved is null)
        {
            // Now its borders are known, its picture can be 16:9 exactly.
            spot = Round(WindowPlacementMath.CameraWindow(null, bounds, scale, _borderWidth, _borderHeight));
            ChatWindowNative.MoveAndSize(hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
            MeasureBorders(hwnd);
        }

        _feed.Changed += _feedChanged;
        _feed.SetBuffer(_buffer.Info);
        UpdateMaxSize(hwnd);
        _buffer.Watch(OnFrameArrived);
        _ready = true;
        CameraWindowNative.ShowInFront(hwnd);
        _logger.LogInformation("Camera window is showing, {Width}×{Height}.", spot.Width, spot.Height);
    }

    /// <summary>
    /// Makes its picture <paramref name="width"/> pixels wide, with the shape of what it shows, on the screen it's
    /// mostly on, around the same middle. Then it comes to the front.
    /// </summary>
    public void ResizePicture(int width)
    {
        var hwnd = _hwnd;
        if (hwnd == 0 || width < 2)
        {
            return;
        }

        CameraWindowNative.BringToFront(hwnd);
        var (shapeWidth, shapeHeight) = PictureShape();
        double pictureWidth = width;
        var pictureHeight = (double)width * shapeHeight / shapeWidth;
        var fit = Math.Min(1, Math.Min(WindowPlacementMath.CameraWindowPictureMaxWidth / pictureWidth, WindowPlacementMath.CameraWindowPictureMaxHeight / pictureHeight));
        pictureWidth = Math.Round(pictureWidth * fit);
        pictureHeight = Math.Round(pictureHeight * fit);

        var rect = ChatWindowNative.WindowRect(hwnd);
        var screens = ChatWindowNative.Screens();
        if (screens.Count == 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var current = Placement(rect);
        var screen = screens.MaxBy(s => Overlap(current, s.Bounds))!.Bounds;
        var (windowWidth, windowHeight) = WindowPlacementMath.CameraWindowSize(pictureWidth, pictureHeight, screen, _borderWidth, _borderHeight);
        var spot = Round(WindowPlacementMath.FitInside(
            new WindowPlacement
            {
                Left = rect.Left + ((rect.Width - windowWidth) / 2),
                Top = rect.Top + ((rect.Height - windowHeight) / 2),
                Width = windowWidth,
                Height = windowHeight,
            },
            screen));

        _shapeToFrame = false;
        ChatWindowNative.MoveAndSize(hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
        MeasureBorders(hwnd);
        UpdateMaxSize(hwnd);
        SavePlacement(hwnd);
    }

    public void BringToFront()
    {
        if (_hwnd is var hwnd and not 0)
        {
            CameraWindowNative.BringToFront(hwnd);
        }
    }

    /// <summary>Remembers where it is, stops its picture and closes it. Quietly: <see cref="Closed"/> isn't raised.</summary>
    public void Close()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        var hwnd = _hwnd;
        if (_saveTimer.IsEnabled && hwnd != 0)
        {
            SavePlacement(hwnd);
        }

        StopPicture();
        _hwnd = 0;
        if (hwnd != 0 && !_destroyed)
        {
            CameraWindowNative.Destroy(hwnd);
        }

        ReleaseBuffers();
        if (hwnd != 0)
        {
            _logger.LogInformation("Camera window closed. It showed {Pictures} pictures.", FramesShown);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        // Nothing may escape into Windows from here.
        CameraPopOutWindow? window = null;
        try
        {
            window = Find(hwnd);
            if (window is not null && window.OnMessage(hwnd, message, wParam, lParam, out var handled))
            {
                return handled;
            }
        }
        catch (Exception ex)
        {
            try
            {
                window?._logger.LogWarning(ex, "The camera window couldn't handle a message from Windows");
            }
            catch
            {
                // Logging is best effort here.
            }
        }

        try
        {
            return CameraWindowNative.DefaultProc(hwnd, message, wParam, lParam);
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (message == CameraWindowNative.WmNcDestroy)
            {
                t_windows?.Remove(hwnd);
            }
        }
    }

    private static CameraPopOutWindow? Find(nint hwnd)
    {
        var windows = t_windows ??= [];
        if (windows.TryGetValue(hwnd, out var window))
        {
            return window;
        }

        if (t_creating is { } creating)
        {
            windows[hwnd] = creating;
            return creating;
        }

        return null;
    }

    /// <summary>One message. True with its answer when it's handled here; false for Windows' usual handling.</summary>
    private bool OnMessage(nint hwnd, uint message, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (message)
        {
            case CameraWindowNative.WmPaint:
                Paint(hwnd);
                return true;

            case CameraWindowNative.WmPrintClient when wParam != 0:
                // Capture tools that ask the window to draw itself (PrintWindow) get the same picture.
                Draw(wParam, CameraWindowNative.ClientRect(hwnd));
                return true;

            case CameraWindowNative.WmEraseBackground:
                // Every paint covers the whole window, so clearing it first would only flicker.
                result = 1;
                return true;

            case CameraWindowNative.WmGetMinMaxInfo:
            {
                var info = (CameraWindowNative.MinMaxInfo*)lParam;
                info->MinTrackSize.X = Math.Max(info->MinTrackSize.X, (int)WindowPlacementMath.CameraWindowMinWidth);
                info->MinTrackSize.Y = Math.Max(info->MinTrackSize.Y, (int)WindowPlacementMath.CameraWindowMinHeight);
                return true;
            }

            case CameraWindowNative.WmSizing when wParam is >= 1 and <= 8:
                KeepShape((int)wParam, (ChatWindowNative.NativeRect*)lParam);
                result = 1;
                return true;

            case CameraWindowNative.WmEnterSizeMove:
                _sizing = true;
                return false;

            case CameraWindowNative.WmExitSizeMove:
                _sizing = false;
                if (_ready)
                {
                    _shapeToFrame = false;
                    MeasureBorders(hwnd);
                    UpdateMaxSize(hwnd);
                    SavePlacement(hwnd);
                }

                return false;

            case CameraWindowNative.WmSize:
                if (_ready && !_sizing && (int)wParam != CameraWindowNative.SizeMinimized)
                {
                    MeasureBorders(hwnd);
                    UpdateMaxSize(hwnd);
                    QueueSave();
                }

                return false;

            case CameraWindowNative.WmMove:
                if (_ready && !_sizing)
                {
                    QueueSave();
                }

                return false;

            case CameraWindowNative.WmSysCommand:
                // A minimized window gives captures no picture, and a maximized one a stretched one.
                return (int)(wParam & 0xFFF0) is CameraWindowNative.ScMinimize or CameraWindowNative.ScMaximize;

            case CameraWindowNative.WmDpiChanged:
                // On a screen with other scaling it keeps its size in pixels, so the picture captured stays as sharp.
                return true;

            case CameraWindowNative.WmClose:
                if (!_closing)
                {
                    _ = _dispatcher.InvokeAsync(() => CloseClicked?.Invoke(this, EventArgs.Empty));
                }

                return true;

            case CameraWindowNative.WmNcDestroy:
                OnDestroyed();
                return false;

            default:
                return false;
        }
    }

    private void Paint(nint hwnd)
    {
        CameraWindowNative.PaintStruct paint;
        var hdc = CameraWindowNative.BeginPaint(hwnd, &paint);
        if (hdc == 0)
        {
            return;
        }

        var reshape = false;
        try
        {
            reshape = Draw(hdc, CameraWindowNative.ClientRect(hwnd)) && _shapeToFrame && _ready && !_sizing;
        }
        finally
        {
            CameraWindowNative.EndPaint(hwnd, &paint);
        }

        if (reshape)
        {
            ShapeToFrame(hwnd);
        }
    }

    /// <summary>
    /// Draws the latest picture, as big as fits, with black around it only where its shape differs. True when it has
    /// a picture whose shape differs from the window's.
    /// </summary>
    private bool Draw(nint hdc, ChatWindowNative.NativeRect client)
    {
        ReadLatest();
        var box = WindowPlacementMath.CameraPictureBox(_frame.Width, _frame.Height, client.Width, client.Height);
        if (!Showing() || box.Width <= 0 || box.Height <= 0)
        {
            CameraWindowNative.FillBlack(hdc, 0, 0, client.Width, client.Height);
            return false;
        }

        fixed (byte* bits = _front)
        {
            CameraWindowNative.DrawPicture(hdc, bits, _frame.Width, _frame.Height, _frame.Stride, box.Left, box.Top, box.Width, box.Height);
        }

        CameraWindowNative.FillBlack(hdc, 0, 0, client.Width, box.Top);
        CameraWindowNative.FillBlack(hdc, 0, box.Bottom, client.Width, client.Height);
        CameraWindowNative.FillBlack(hdc, 0, box.Top, box.Left, box.Bottom);
        CameraWindowNative.FillBlack(hdc, box.Right, box.Top, client.Width, box.Bottom);
        return box.Width != client.Width || box.Height != client.Height;
    }

    /// <summary>Whether there's a picture to show: the engine draws into the window, and has drawn something.</summary>
    private bool Showing() =>
        _haveFrame && _buffer is { } buffer && buffer.Reader.IsActive && _feed.Status == FrameFeedStatus.Running;

    /// <summary>Copies the engine's newest picture, when there is one it hasn't shown. A torn copy is thrown away.</summary>
    private void ReadLatest()
    {
        if (_buffer is not { } buffer || !buffer.Reader.IsReady || buffer.Reader.FrameSequence == _seen)
        {
            return;
        }

        if (buffer.Reader.TryReadLatest(_back, out var frame))
        {
            (_front, _back) = (_back, _front);
            _frame = frame;
            _haveFrame = true;
            _seen = frame.Sequence;
            FramesShown++;
        }
    }

    /// <summary>
    /// The first time it opens, its picture area is 16:9 until the first picture arrives. When her camera has another
    /// shape (4:3, say), the window takes that shape once, around the same middle, so the capture has no black bars.
    /// </summary>
    private void ShapeToFrame(nint hwnd)
    {
        _shapeToFrame = false;
        var client = CameraWindowNative.ClientRect(hwnd);
        var box = WindowPlacementMath.CameraPictureBox(_frame.Width, _frame.Height, client.Width, client.Height);
        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        var rect = ChatWindowNative.WindowRect(hwnd);
        var width = Math.Max(box.Width + _borderWidth, (int)WindowPlacementMath.CameraWindowMinWidth);
        var height = Math.Max(box.Height + _borderHeight, (int)WindowPlacementMath.CameraWindowMinHeight);
        ChatWindowNative.MoveAndSize(hwnd, rect.Left + ((rect.Width - width) / 2), rect.Top + ((rect.Height - height) / 2), width, height);
        MeasureBorders(hwnd);
        UpdateMaxSize(hwnd);
        SavePlacement(hwnd);
    }

    /// <summary>While she drags an edge or corner: the picture keeps its shape, and stays between the smallest and biggest.</summary>
    private void KeepShape(int edge, ChatWindowNative.NativeRect* rect)
    {
        var (shapeWidth, shapeHeight) = PictureShape();
        var next = WindowPlacementMath.CameraWindowSizing(
            edge,
            new PixelRect(rect->Left, rect->Top, rect->Right, rect->Bottom),
            _borderWidth,
            _borderHeight,
            shapeWidth,
            shapeHeight);
        rect->Left = next.Left;
        rect->Top = next.Top;
        rect->Right = next.Right;
        rect->Bottom = next.Bottom;
    }

    /// <summary>The shape of what it shows: the latest picture's, or 16:9 before the first one.</summary>
    private (int Width, int Height) PictureShape() =>
        _haveFrame && _frame.Width > 0 && _frame.Height > 0
            ? (_frame.Width, _frame.Height)
            : ((int)WindowPlacementMath.CameraWindowPictureWidth, (int)WindowPlacementMath.CameraWindowPictureHeight);

    private void MeasureBorders(nint hwnd)
    {
        var rect = ChatWindowNative.WindowRect(hwnd);
        var client = CameraWindowNative.ClientRect(hwnd);
        if (rect.Width <= 0 || rect.Height <= 0 || client.Width <= 0 || client.Height <= 0)
        {
            return;
        }

        _borderWidth = Math.Max(0, rect.Width - client.Width);
        _borderHeight = Math.Max(0, rect.Height - client.Height);
    }

    /// <summary>Tells the engine how big the picture area is, so it never draws a bigger picture than the window shows.</summary>
    private void UpdateMaxSize(nint hwnd)
    {
        var client = CameraWindowNative.ClientRect(hwnd);
        _feed.SetMaxSize(client.Width, client.Height);
    }

    private void OnFrameArrived() => CameraWindowNative.Invalidate(_hwnd);

    private void QueueSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SavePlacement(nint hwnd)
    {
        _saveTimer.Stop();
        if (hwnd == 0 || CameraWindowNative.IsMinimized(hwnd))
        {
            return;
        }

        var rect = ChatWindowNative.WindowRect(hwnd);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        if (_settings.Current.CameraWindow.Placement is { } saved
            && saved.Left == rect.Left && saved.Top == rect.Top && saved.Width == rect.Width && saved.Height == rect.Height)
        {
            return;
        }

        try
        {
            _settings.Update(s => s.CameraWindow.Placement = Placement(rect));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember where the camera window is");
        }
    }

    /// <summary>The engine stops drawing into the window, and nothing asks it to paint again.</summary>
    private void StopPicture()
    {
        _ready = false;
        _saveTimer.Stop();
        _feed.Changed -= _feedChanged;
        _buffer?.StopWatching();
        try
        {
            _feed.SetBuffer(null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't stop the camera window's picture");
        }
    }

    private void ReleaseBuffers()
    {
        _buffer?.Dispose();
        _buffer = null;
        _front = [];
        _back = [];
        _haveFrame = false;
    }

    /// <summary>The window is gone. When that wasn't <see cref="Close"/>, it tidies up and says so.</summary>
    private void OnDestroyed()
    {
        _destroyed = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        _hwnd = 0;
        StopPicture();
        ReleaseBuffers();
        _logger.LogInformation("The camera window was closed by Windows. It showed {Pictures} pictures.", FramesShown);
        _ = _dispatcher.InvokeAsync(() => Closed?.Invoke(this, EventArgs.Empty));
    }

    private static WindowPlacement Placement(ChatWindowNative.NativeRect rect) =>
        new() { Left = rect.Left, Top = rect.Top, Width = rect.Width, Height = rect.Height };

    private static (int Left, int Top, int Width, int Height) Round(WindowPlacement placement) =>
        ((int)Math.Round(placement.Left), (int)Math.Round(placement.Top), (int)Math.Round(placement.Width), (int)Math.Round(placement.Height));

    private static double Overlap(WindowPlacement placement, ScreenBounds screen)
    {
        var width = Math.Min(placement.Left + placement.Width, screen.Right) - Math.Max(placement.Left, screen.Left);
        var height = Math.Min(placement.Top + placement.Height, screen.Bottom) - Math.Max(placement.Top, screen.Top);
        return width > 0 && height > 0 ? width * height : 0;
    }
}
