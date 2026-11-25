using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell.Windows;

/// <summary>Which edges of a pop-out window she grabbed (named in its XAML, in each handle's Tag). None moves the whole window.</summary>
[Flags]
internal enum ResizeEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>What differs between one pop-out window and another: how small it can get, and where its place is kept.</summary>
internal sealed record PopOutWindowKind(
    string Name,
    double MinWidth,
    double MinHeight,
    Func<WindowPlacement?, IReadOnlyList<ScreenBounds>, double, WindowPlacement> Fit,
    Func<ISettingsService, WindowPlacement?> Saved,
    Action<ISettingsService, WindowPlacement> Save);

/// <summary>
/// What the borderless pop-out windows over her game (the chat window and the soundboard) have in common: they sit
/// where she left them, fully on one screen, and she moves and resizes them by hand. They never become the active
/// window, so Windows' own dragging can't be used (it would take the keyboard from the game): the mouse is followed
/// here instead.
/// </summary>
internal sealed class PopOutWindowBehavior
{
    /// <summary>How often the mouse is followed while she drags or resizes (only then).</summary>
    private static readonly TimeSpan DragPoll = TimeSpan.FromMilliseconds(15);

    private readonly FrameworkElement _root;
    private readonly Func<nint> _handle;
    private readonly Func<bool> _closed;
    private readonly PopOutWindowKind _kind;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly Action? _afterDrag;
    private readonly DispatcherTimer _dragTimer;
    private Drag? _drag;

    /// <param name="root">The element that gets the mouse while she drags.</param>
    /// <param name="handle">The window's handle, once it has one.</param>
    /// <param name="closed">Whether the window has closed.</param>
    /// <param name="afterDrag">Runs after a drag ended and the window's place was kept.</param>
    public PopOutWindowBehavior(
        FrameworkElement root,
        Dispatcher dispatcher,
        Func<nint> handle,
        Func<bool> closed,
        PopOutWindowKind kind,
        ISettingsService settings,
        ILogger logger,
        Action? afterDrag = null)
    {
        _root = root;
        _handle = handle;
        _closed = closed;
        _kind = kind;
        _settings = settings;
        _logger = logger;
        _afterDrag = afterDrag;
        _dragTimer = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = DragPoll };
        _dragTimer.Tick += OnDragTick;
    }

    /// <summary>True while she's dragging or resizing.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>Stops following the mouse, because the window is closing.</summary>
    public void Stop()
    {
        EndDrag(save: false);
        _dragTimer.Stop();
    }

    /// <summary>Puts the window where she left it, fully on one screen, in that screen's pixels.</summary>
    public (int Left, int Top, int Width, int Height) MoveToSavedSpot()
    {
        var hwnd = _handle();
        var screens = ChatWindowNative.Screens();
        var bounds = screens.Select(s => s.Bounds).ToList();
        var spot = _kind.Fit(_kind.Saved(_settings), bounds, screens.Count > 0 ? screens[0].Scale : 1);
        var screen = screens.MaxBy(s => Overlap(spot, s.Bounds));
        if (screen is not null)
        {
            spot = WindowPlacementMath.FitInside(
                new WindowPlacement
                {
                    Left = spot.Left,
                    Top = spot.Top,
                    Width = Math.Max(spot.Width, Math.Ceiling(_kind.MinWidth * screen.Scale)),
                    Height = Math.Max(spot.Height, Math.Ceiling(_kind.MinHeight * screen.Scale)),
                },
                screen.Bounds);
        }

        var place = Round(spot);

        // Twice: moving onto a screen with other scaling makes WPF resize the window for it, and the second puts it
        // exactly where it was.
        ChatWindowNative.Place(hwnd, place.Left, place.Top, place.Width, place.Height);
        ChatWindowNative.Place(hwnd, place.Left, place.Top, place.Width, place.Height);
        return place;
    }

    /// <summary>She pressed the mouse on the window: on one of its edges that resizes it, anywhere else that moves it.</summary>
    public void OnRootMouseDown(MouseButtonEventArgs e)
    {
        if (_closed() || _handle() == 0 || _drag is not null) return;
        var edges = (e.OriginalSource as FrameworkElement)?.Tag is string tag && Enum.TryParse<ResizeEdges>(tag, out var parsed)
            ? parsed
            : ResizeEdges.None;
        BeginDrag(edges, PressPoint(e));
        e.Handled = true;
    }

    public void OnRootMouseMove()
    {
        if (_drag is not null) Track();
    }

    public void OnRootMouseUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        EndDrag(save: true);
        e.Handled = true;
    }

    /// <param name="save">Keep where the window ended up; false when it's closing.</param>
    public void EndDrag(bool save)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        _dragTimer.Stop();
        if (_root.IsMouseCaptured) _root.ReleaseMouseCapture();
        if (!save || _closed() || _handle() == 0) return;

        // Where the mouse is now: the timer can see the button let go before the last moves of the mouse were followed.
        FollowMouse(drag);
        KeepOnScreen();
        SavePlacement();
        _afterDrag?.Invoke();
    }

    /// <summary>
    /// Where she pressed the button, in screen pixels. WPF gives the spot from the press itself, not where the mouse
    /// is now, which may be further along if she was quick or the window was busy.
    /// </summary>
    private ChatWindowNative.NativePoint PressPoint(MouseButtonEventArgs e)
    {
        try
        {
            if (PresentationSource.FromVisual(_root) is not null)
            {
                var point = _root.PointToScreen(e.GetPosition(_root));
                return new ChatWindowNative.NativePoint { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) };
            }
        }
        catch (InvalidOperationException)
        {
        }

        return ChatWindowNative.Cursor();
    }

    private void OnDragTick(object? sender, EventArgs e) => Track();

    private void BeginDrag(ResizeEdges edges, ChatWindowNative.NativePoint press)
    {
        var rect = ChatWindowNative.WindowRect(_handle());
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var screens = ChatWindowNative.Screens();
        var (fractionX, fractionY) = ChatWindowDrag.Grab(press.X, press.Y, rect.Left, rect.Top, rect.Width, rect.Height);
        _drag = new Drag(
            edges,
            press,
            rect,
            fractionX,
            fractionY,
            screens,
            ScreenAt(screens, rect.Left + rect.Width / 2.0, rect.Top + rect.Height / 2.0));
        _root.CaptureMouse();
        _dragTimer.Start();
    }

    /// <summary>
    /// Follows the mouse while she drags or resizes. The window is moved by hand because it never becomes the active
    /// window, and Windows' own dragging would make it active (taking the keyboard from the game).
    /// </summary>
    private void Track()
    {
        if (_drag is not { } drag || _closed()) return;
        if (!ChatWindowNative.IsPrimaryButtonDown())
        {
            EndDrag(save: true);
            return;
        }

        FollowMouse(drag);
    }

    private void FollowMouse(Drag drag)
    {
        var cursor = ChatWindowNative.Cursor();
        var rect = ChatWindowNative.WindowRect(_handle());
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (drag.Edges == ResizeEdges.None)
        {
            MoveUnder(drag, cursor, rect);
        }
        else
        {
            Resize(drag, cursor, rect);
        }
    }

    /// <summary>
    /// Keeps the spot she grabbed under the mouse. Its middle stays on the screen under the mouse, so Windows doesn't
    /// flip its scaling back and forth.
    /// </summary>
    private void MoveUnder(Drag drag, ChatWindowNative.NativePoint cursor, ChatWindowNative.NativeRect rect)
    {
        var hwnd = _handle();
        var screen = ScreenAt(drag.Screens, cursor.X, cursor.Y)?.Bounds;
        var (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, rect.Width, rect.Height, screen);
        if (left == rect.Left && top == rect.Top) return;
        var dpi = ChatWindowNative.Dpi(hwnd);
        ChatWindowNative.Move(hwnd, left, top);
        var newDpi = ChatWindowNative.Dpi(hwnd);
        if (dpi == newDpi || dpi == 0 || newDpi == 0) return;

        // It moved onto a screen with other scaling, so it was resized for that screen wherever Windows suggested. Put it
        // back under the mouse straight away, so where it ends up doesn't depend on how fast the mouse moved.
        var width = ChatWindowDrag.Rescale(rect.Width, dpi, newDpi);
        var height = ChatWindowDrag.Rescale(rect.Height, dpi, newDpi);
        (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, width, height, screen);
        var now = ChatWindowNative.WindowRect(hwnd);
        if (now.Left != left || now.Top != top || now.Width != width || now.Height != height)
        {
            ChatWindowNative.MoveAndSize(hwnd, left, top, width, height);
        }
    }

    /// <summary>Moves the edges she grabbed.</summary>
    private void Resize(Drag drag, ChatWindowNative.NativePoint cursor, ChatWindowNative.NativeRect rect)
    {
        var hwnd = _handle();
        var start = drag.StartRect;
        var dx = cursor.X - drag.Start.X;
        var dy = cursor.Y - drag.Start.Y;
        var scale = ChatWindowNative.Scale(hwnd);
        var minWidth = (int)Math.Ceiling(_kind.MinWidth * scale);
        var minHeight = (int)Math.Ceiling(_kind.MinHeight * scale);
        int l = start.Left, t = start.Top, r = start.Right, btm = start.Bottom;
        var bounds = drag.StartScreen?.Bounds;

        // Resizing stays on the screen it started on, so its scaling doesn't change under her hand.
        if (drag.Edges.HasFlag(ResizeEdges.Left))
        {
            l = Math.Min(start.Left + dx, r - minWidth);
            if (bounds is not null) l = Math.Max(l, (int)Math.Ceiling(bounds.Left));
        }

        if (drag.Edges.HasFlag(ResizeEdges.Right))
        {
            r = Math.Max(start.Right + dx, l + minWidth);
            if (bounds is not null) r = Math.Min(r, (int)Math.Floor(bounds.Right));
        }

        if (drag.Edges.HasFlag(ResizeEdges.Top))
        {
            t = Math.Min(start.Top + dy, btm - minHeight);
            if (bounds is not null) t = Math.Max(t, (int)Math.Ceiling(bounds.Top));
        }

        if (drag.Edges.HasFlag(ResizeEdges.Bottom))
        {
            btm = Math.Max(start.Bottom + dy, t + minHeight);
            if (bounds is not null) btm = Math.Min(btm, (int)Math.Floor(bounds.Bottom));
        }

        if (l != rect.Left || t != rect.Top || r != rect.Right || btm != rect.Bottom)
        {
            ChatWindowNative.MoveAndSize(hwnd, l, t, r - l, btm - t);
        }
    }

    /// <summary>After a drag the window rests fully on one screen: the one most of it is on.</summary>
    private void KeepOnScreen()
    {
        var hwnd = _handle();
        var rect = ChatWindowNative.WindowRect(hwnd);
        var screens = ChatWindowNative.Screens();
        if (screens.Count == 0 || rect.Width <= 0 || rect.Height <= 0) return;
        var spot = Round(_kind.Fit(Placement(rect), screens.Select(s => s.Bounds).ToList(), screens[0].Scale));
        if (spot.Left != rect.Left || spot.Top != rect.Top || spot.Width != rect.Width || spot.Height != rect.Height)
        {
            ChatWindowNative.MoveAndSize(hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
        }
    }

    private void SavePlacement()
    {
        var rect = ChatWindowNative.WindowRect(_handle());
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (_kind.Saved(_settings) is { } saved
            && saved.Left == rect.Left && saved.Top == rect.Top && saved.Width == rect.Width && saved.Height == rect.Height)
        {
            return;
        }

        try
        {
            _kind.Save(_settings, Placement(rect));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember where the {Window} is", _kind.Name);
        }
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

    /// <summary>The screen under a point, or the nearest one when the point is in a gap between screens.</summary>
    private static ScreenInfo? ScreenAt(IReadOnlyList<ScreenInfo> screens, double x, double y)
    {
        ScreenInfo? nearest = null;
        var best = double.MaxValue;
        foreach (var screen in screens)
        {
            var b = screen.Bounds;
            var dx = x < b.Left ? b.Left - x : x >= b.Right ? x - b.Right + 1 : 0;
            var dy = y < b.Top ? b.Top - y : y >= b.Bottom ? y - b.Bottom + 1 : 0;
            var distance = dx * dx + dy * dy;
            if (distance == 0) return screen;
            if (distance < best)
            {
                best = distance;
                nearest = screen;
            }
        }

        return nearest;
    }

    /// <summary>A drag in progress: which edges move (none for moving it), and where it started, in screen pixels.</summary>
    private sealed record Drag(
        ResizeEdges Edges,
        ChatWindowNative.NativePoint Start,
        ChatWindowNative.NativeRect StartRect,
        double FractionX,
        double FractionY,
        IReadOnlyList<ScreenInfo> Screens,
        ScreenInfo? StartScreen);
}
