using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell.Windows;

/// <summary>Which edges of a window over a game she grabbed (named in its XAML, in each handle's Tag). None moves the whole window.</summary>
[Flags]
internal enum ResizeEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>
/// Where a window over a game goes: it sits where she left it, fully on one screen, and she moves and resizes it by
/// hand. It never becomes the active window, so Windows' own dragging can't be used (it would take the keyboard from
/// the game): the mouse is followed here instead.
/// </summary>
internal abstract partial class OverlayGameWindow
{
    /// <summary>How often the mouse is followed while she drags or resizes (only then).</summary>
    private static readonly TimeSpan DragPoll = TimeSpan.FromMilliseconds(15);

    private readonly DispatcherTimer _dragTimer;
    private Drag? _drag;

    /// <summary>Puts the window where she left it, fully on one screen, in that screen's pixels.</summary>
    private User32.NativeRect MoveToSavedSpot()
    {
        var screens = User32.Screens();
        var bounds = screens.Select(s => s.Bounds).ToList();
        var spot = Fit(Saved(Settings.Current).Placement, bounds, screens.Count > 0 ? screens[0].Scale : 1);
        var screen = screens.MaxBy(s => WindowPlacementMath.OverlapArea(spot, s.Bounds));
        if (screen is not null)
        {
            spot = WindowPlacementMath.FitInside(
                new WindowPlacement
                {
                    Left = spot.Left,
                    Top = spot.Top,
                    Width = Math.Max(spot.Width, Math.Ceiling(SmallestSize.Width * screen.Scale)),
                    Height = Math.Max(spot.Height, Math.Ceiling(SmallestSize.Height * screen.Scale)),
                },
                screen.Bounds);
        }

        var place = User32.NativeRect.From(spot);

        // Twice: moving onto a screen with other scaling makes WPF resize the window for it, and the second puts it
        // exactly where it was.
        User32.Place(_hwnd, place);
        User32.Place(_hwnd, place);
        return place;
    }

    /// <summary>She pressed the mouse on the window: on one of its edges that resizes it, anywhere else that moves it.</summary>
    protected void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ClickThrough || _closed || _hwnd == 0 || _drag is not null || sender is not FrameworkElement surface) return;
        var edges = (e.OriginalSource as FrameworkElement)?.Tag is string tag && Enum.TryParse<ResizeEdges>(tag, out var parsed)
            ? parsed
            : ResizeEdges.None;
        BeginDrag(edges, PressPoint(surface, e), surface);
        e.Handled = true;
    }

    protected void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (_drag is not null) Track();
    }

    protected void OnRootMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        EndDrag(save: true);
        e.Handled = true;
    }

    /// <param name="save">Keep where the window ended up; false when it's closing.</param>
    protected void EndDrag(bool save)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        _dragTimer.Stop();
        if (drag.Surface.IsMouseCaptured) drag.Surface.ReleaseMouseCapture();
        if (!save || _closed || _hwnd == 0) return;

        // Where the mouse is now: the timer can see the button let go before the last moves of the mouse were followed.
        FollowMouse(drag);
        KeepOnScreen();
        SavePlacement();
        ScreenMayHaveChanged();
    }

    /// <summary>
    /// Where she pressed the button, in screen pixels. WPF gives the spot from the press itself, not where the mouse
    /// is now, which may be further along if she was quick or the window was busy.
    /// </summary>
    private static User32.NativePoint PressPoint(FrameworkElement surface, MouseButtonEventArgs e)
    {
        try
        {
            if (PresentationSource.FromVisual(surface) is not null)
            {
                var point = surface.PointToScreen(e.GetPosition(surface));
                return new User32.NativePoint { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) };
            }
        }
        catch (InvalidOperationException)
        {
        }

        return User32.Cursor();
    }

    private void OnDragTick(object? sender, EventArgs e) => Track();

    private void BeginDrag(ResizeEdges edges, User32.NativePoint press, FrameworkElement surface)
    {
        var rect = User32.WindowRect(_hwnd);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var screens = User32.Screens();
        var (fractionX, fractionY) = ChatWindowDrag.Grab(press.X, press.Y, rect.Left, rect.Top, rect.Width, rect.Height);
        _drag = new Drag(
            edges,
            press,
            rect,
            fractionX,
            fractionY,
            screens,
            ScreenAt(screens, rect.Left + rect.Width / 2.0, rect.Top + rect.Height / 2.0),
            surface);
        surface.CaptureMouse();
        _dragTimer.Start();
    }

    /// <summary>
    /// Follows the mouse while she drags or resizes. The window is moved by hand because it never becomes the active
    /// window, and Windows' own dragging would make it active (taking the keyboard from the game).
    /// </summary>
    private void Track()
    {
        if (_drag is not { } drag || _closed) return;
        if (!User32.IsPrimaryButtonDown())
        {
            EndDrag(save: true);
            return;
        }

        FollowMouse(drag);
    }

    private void FollowMouse(Drag drag)
    {
        var cursor = User32.Cursor();
        var rect = User32.WindowRect(_hwnd);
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
    private void MoveUnder(Drag drag, User32.NativePoint cursor, User32.NativeRect rect)
    {
        var screen = ScreenAt(drag.Screens, cursor.X, cursor.Y)?.Bounds;
        var (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, rect.Width, rect.Height, screen);
        if (left == rect.Left && top == rect.Top) return;
        var dpi = User32.Dpi(_hwnd);
        User32.Move(_hwnd, left, top);
        var newDpi = User32.Dpi(_hwnd);
        if (dpi == newDpi || dpi == 0 || newDpi == 0) return;

        // It moved onto a screen with other scaling, so it was resized for that screen wherever Windows suggested. Put it
        // back under the mouse straight away, so where it ends up doesn't depend on how fast the mouse moved.
        var width = ChatWindowDrag.Rescale(rect.Width, dpi, newDpi);
        var height = ChatWindowDrag.Rescale(rect.Height, dpi, newDpi);
        (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, width, height, screen);
        var now = User32.WindowRect(_hwnd);
        if (now.Left != left || now.Top != top || now.Width != width || now.Height != height)
        {
            User32.MoveAndSize(_hwnd, left, top, width, height);
        }
    }

    /// <summary>Moves the edges she grabbed.</summary>
    private void Resize(Drag drag, User32.NativePoint cursor, User32.NativeRect rect)
    {
        var start = drag.StartRect;
        var dx = cursor.X - drag.Start.X;
        var dy = cursor.Y - drag.Start.Y;
        var scale = User32.Scale(_hwnd);
        var minWidth = (int)Math.Ceiling(SmallestSize.Width * scale);
        var minHeight = (int)Math.Ceiling(SmallestSize.Height * scale);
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
            User32.MoveAndSize(_hwnd, l, t, r - l, btm - t);
        }
    }

    /// <summary>After a drag the window rests fully on one screen: the one most of it is on.</summary>
    private void KeepOnScreen()
    {
        var rect = User32.WindowRect(_hwnd);
        var screens = User32.Screens();
        if (screens.Count == 0 || rect.Width <= 0 || rect.Height <= 0) return;
        var spot = User32.NativeRect.From(Fit(rect.ToPlacement(), screens.Select(s => s.Bounds).ToList(), screens[0].Scale));
        if (spot.Left != rect.Left || spot.Top != rect.Top || spot.Width != rect.Width || spot.Height != rect.Height)
        {
            User32.MoveAndSize(_hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
        }
    }

    private void SavePlacement()
    {
        var rect = User32.WindowRect(_hwnd);
        if (rect.Width <= 0 || rect.Height <= 0 || rect.Matches(Saved(Settings.Current).Placement)) return;
        try
        {
            Settings.Update(s => Saved(s).Placement = rect.ToPlacement());
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't remember where the {Window} is", _name);
        }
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

    /// <summary>
    /// A drag in progress: which edges move (none for moving it), where it started, in screen pixels, and the part of the
    /// window that has the mouse meanwhile.
    /// </summary>
    private sealed record Drag(
        ResizeEdges Edges,
        User32.NativePoint Start,
        User32.NativeRect StartRect,
        double FractionX,
        double FractionY,
        IReadOnlyList<ScreenInfo> Screens,
        ScreenInfo? StartScreen,
        FrameworkElement Surface);
}
