using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell.Windows;

/// <summary>
/// A borderless window on top of her game: the chat window and the pop-out soundboard. It never becomes the active
/// window, so the game keeps the keyboard (that's why it moves itself while she drags it, see the .Drag part); it isn't
/// in Alt+Tab or on the taskbar; it's left out of screen captures, so viewers don't see it; and it only draws when
/// something it shows changes.
/// </summary>
internal abstract partial class OverlayGameWindow : Window, IHostedWindow
{
    private readonly string _name;
    private readonly string _title;
    private nint _hwnd;
    private volatile bool _closed;
    private int _renderQueued;
    private int _activations;
    private ActivationRefusals? _refusals;

    /// <param name="name">What the log calls it ("chat window").</param>
    protected OverlayGameWindow(ISettingsService settings, ILogger logger, string name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        Settings = settings;
        Logger = logger;
        _name = name;
        _title = string.Concat(name[..1].ToUpperInvariant(), name[1..]);
        _dragTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = DragPoll };
        _dragTimer.Tick += OnDragTick;
    }

    /// <summary>She pressed the close button.</summary>
    public event EventHandler? CloseClicked;

    /// <summary>The window's handle, once it has one (for checks).</summary>
    internal nint Handle => _hwnd;

    /// <summary>What Windows said about leaving the window out of screen captures.</summary>
    internal CaptureExclusion? CaptureExclusion { get; private set; }

    /// <summary>How many times Windows made it the active window; it should stay 0 (for checks).</summary>
    internal int Activations => _activations;

    /// <summary>How many times Windows was kept from making it the active window or giving it the keyboard (for checks).</summary>
    internal int ActivationsRefused => _refusals?.Count ?? 0;

    protected ISettingsService Settings { get; }

    protected ILogger Logger { get; }

    /// <summary>True once it has closed. Safe on any thread.</summary>
    protected bool IsClosed => _closed;

    /// <summary>Clicks go through it to the game, and it can't be dragged (the chat window while it's locked).</summary>
    protected virtual bool ClickThrough => false;

    /// <summary>The smallest it can be, in pixels at 100% scaling.</summary>
    protected abstract Size SmallestSize { get; }

    /// <summary>Shows it where she left it, without taking the keyboard from the game.</summary>
    public void Open()
    {
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        CaptureExclusion = User32.KeepOutOfCaptures(_hwnd);
        var spot = MoveToSavedSpot();
        BeforeShow();
        Render();
        Show();

        // Showing it can move it a little when its screen's scaling differs from the main screen's.
        var rect = User32.WindowRect(_hwnd);
        if (rect.Left != spot.Left || rect.Top != spot.Top || rect.Width != spot.Width || rect.Height != spot.Height)
        {
            User32.Place(_hwnd, spot);
        }

        if (!CaptureExclusion.KeptOut)
        {
            CaptureExclusion = User32.KeepOutOfCaptures(_hwnd);
        }

        if (CaptureExclusion.KeptOut)
        {
            Logger.LogInformation("{Window} is left out of screen captures and screenshots.", _title);
        }
        else
        {
            Logger.LogInformation(
                "Windows didn't leave the {Window} out of screen captures (error {Error}, display affinity {Affinity}).",
                _name,
                CaptureExclusion.Error,
                CaptureExclusion.ReadBack);
        }

        AfterShow();
    }

    /// <summary>Where it opens, from where she left it (or null): one of <see cref="WindowPlacementMath"/>'s windows.</summary>
    protected abstract WindowPlacement Fit(WindowPlacement? saved, IReadOnlyList<ScreenBounds> screens, double scale);

    /// <summary>Its part of <paramref name="settings"/>, where its place is kept.</summary>
    protected abstract IPopOutWindowSettings Saved(AppSettings settings);

    /// <summary>Draws what it shows. Only on its thread.</summary>
    protected abstract void Render();

    /// <summary>It has closed: stops its timers and stops listening.</summary>
    protected abstract void TidyUp();

    /// <summary>Says in the log how it went while it was open, last of all as it closes.</summary>
    protected abstract void LogClosed();

    /// <summary>Gets it ready to show, before it's drawn for the first time.</summary>
    protected virtual void BeforeShow()
    {
    }

    /// <summary>It's showing now.</summary>
    protected virtual void AfterShow()
    {
    }

    /// <summary>It may be on another screen now: a drag ended, or a screen was plugged in, taken away or changed.</summary>
    protected virtual void ScreenMayHaveChanged()
    {
    }

    /// <summary>Draws on the window's thread once, however many changes came in meanwhile.</summary>
    protected void QueueRender()
    {
        if (_closed || Interlocked.Exchange(ref _renderQueued, 1) == 1) return;
        var dispatcher = Dispatcher;
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(
            () =>
            {
                Interlocked.Exchange(ref _renderQueued, 0);
                Render();
            },
            DispatcherPriority.Background);
    }

    protected void OnCloseClick(object sender, RoutedEventArgs e) => CloseClicked?.Invoke(this, EventArgs.Empty);

    /// <summary>Its extended style again, after <see cref="ClickThrough"/> changed.</summary>
    protected void ApplyExStyle()
    {
        if (_hwnd != 0)
        {
            ChatWindowNative.SetExStyle(_hwnd, ChatWindowNative.WantedExStyle(ChatWindowNative.GetExStyle(_hwnd), ClickThrough));
        }
    }

    protected static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);

        // A button let go over the game doesn't always reach this window (it's never the active one), so WPF can
        // think a scroll bar or slider is still held. Let go of it once the mouse is back.
        if (_drag is null && Mouse.Captured is Visual captured && IsAncestorOf(captured) && !User32.IsPrimaryButtonDown())
        {
            Mouse.Capture(null);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplyExStyle();

        // WS_EX_NOACTIVATE doesn't cover everything: moving onto a screen with other scaling would still make it the
        // active window within Stream Studio. This says no to that too.
        _refusals = ChatWindowNative.RefuseActivation(_hwnd, out var error);
        if (_refusals is null)
        {
            Logger.LogWarning("Couldn't keep Windows from making the {Window} active (error {Error}).", _name, error);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        EndDrag(save: false);
        _dragTimer.Stop();
        TidyUp();
        ChatWindowNative.EndRefusingActivation(_hwnd);
        if (ActivationsRefused > 0)
        {
            Logger.LogInformation("Kept the {Window} from becoming the active window or taking the keyboard {Count} times.", _name, ActivationsRefused);
        }

        LogClosed();
        base.OnClosed(e);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case User32.WmMouseActivate:
                // A click works, but never makes this the active window: the game keeps the keyboard.
                handled = true;
                return User32.MaNoActivate;
            case ChatWindowNative.WmWindowPosChanging:
                ChatWindowNative.AddNoActivate(lParam);
                break;
            case ChatWindowNative.WmStyleChanging when unchecked((int)wParam.ToInt64()) == ChatWindowNative.GwlExStyle:
                ChatWindowNative.KeepExStyle(lParam, ClickThrough);
                break;
            case ChatWindowNative.WmActivate when (wParam.ToInt64() & 0xFFFF) != ChatWindowNative.WaInactive:
                _activations++;
                Logger.LogWarning("The {Window} was made the active window ({Count} so far).", _name, _activations);
                break;
            case ChatWindowNative.WmDisplayChange:
                ScreenMayHaveChanged();
                break;
        }

        return 0;
    }
}
