using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Shell;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App;

/// <summary>
/// The chat window she puts over her game: Twitch chat as plain words on a see-through background, always on top.
/// Locked, clicks and the mouse wheel go straight through it. Unlocked, she can drag it, resize it from its edges,
/// scroll back, and change how dark it is and how big the words are. It never becomes the active window, so the game
/// keeps the keyboard; that's why it moves itself while she drags instead of using Windows' own window dragging.
/// It only draws when chat changes (at most four times a second), never on a timer.
/// </summary>
internal sealed partial class GameChatWindow : Window
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>How often the mouse is followed while she drags or resizes (only then).</summary>
    private static readonly TimeSpan DragPoll = TimeSpan.FromMilliseconds(15);

    private const int BrushCacheLimit = 256;

    private static readonly SolidColorBrush TextBrush = Frozen(0xF7, 0xF2, 0xFF);
    private static readonly SolidColorBrush OtherBadge = Frozen(0x6B, 0x72, 0x80);
    private static readonly Dictionary<string, SolidColorBrush> BadgeBrushes = new(StringComparer.Ordinal)
    {
        ["streamer"] = Frozen(0xB9, 0x1C, 0x1C),
        ["mod"] = Frozen(0x04, 0x78, 0x57),
        ["vip"] = Frozen(0xBE, 0x18, 0x5D),
        ["sub"] = Frozen(0x6D, 0x28, 0xD9),
    };

    private readonly ChatWindowFeed _feed;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly EmoteImages<BitmapSource> _emotes;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _dragTimer;
    private readonly Dictionary<string, TextBlock> _lines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _waiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SolidColorBrush> _brushes = new(StringComparer.Ordinal);
    private readonly bool _ready;
    private nint _hwnd;
    private bool _locked;
    private double _background;
    private double _textSize;
    private int _renderQueued;
    private volatile bool _closed;
    private bool _applyingSlider;
    private long _renders;
    private TimeSpan _renderTime;
    private int _activations;
    private ActivationRefusals? _refusals;
    private Drag? _drag;
    private ChatWindowScreen? _where;
    private bool _whereQueued;
    private string? _viewerText;

    public GameChatWindow(ChatWindowFeed feed, ISettingsService settings, ILogger logger, bool locked, string lockHint)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        _feed = feed;
        _settings = settings;
        _logger = logger;
        _locked = locked;
        var saved = settings.Current.ChatWindow;
        _background = Math.Round(Math.Clamp(double.IsFinite(saved.Background) ? saved.Background : ChatWindowSettings.DefaultBackground, ChatWindowSettings.MinBackground, ChatWindowSettings.MaxBackground), 2);
        _textSize = ChatWindowPresenter.TextSizeStep(saved.TextSize, 0);

        InitializeComponent();
        LockHint.Text = lockHint;
        _emotes = new EmoteImages<BitmapSource>(DecodeAsync, logger);
        _emotes.Loaded += OnEmoteLoaded;
        _feed.Changed += OnFeedChanged;
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SaveDelay };
        _saveTimer.Tick += OnSaveTick;
        _dragTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = DragPoll };
        _dragTimer.Tick += OnDragTick;
        SourceInitialized += OnSourceInitialized;
        _ready = true;
    }

    [Flags]
    private enum ResizeEdges
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8,
    }

    /// <summary>She pressed the close button.</summary>
    public event EventHandler? CloseClicked;

    /// <summary>She pressed the Clip button.</summary>
    public event EventHandler? ClipClicked;

    /// <summary>She pressed the Lock button.</summary>
    public event EventHandler? LockClicked;

    /// <summary><see cref="Where"/> changed. Raised on the window's thread, after whatever opened or moved it has finished.</summary>
    public event EventHandler? WhereChanged;

    /// <summary>The screen it's on and whether it's kept out of screen captures, once it's showing.</summary>
    internal ChatWindowScreen? Where => _where;

    /// <summary>The window's handle, once it has one (for checks).</summary>
    internal nint Handle => _hwnd;

    /// <summary>What Windows said about leaving the window out of screen captures.</summary>
    internal CaptureExclusion? CaptureExclusion { get; private set; }

    /// <summary>How many times the chat was drawn, and the time spent building it (for checks).</summary>
    internal long Renders => _renders;

    internal TimeSpan RenderTime => _renderTime;

    /// <summary>How many times Windows made it the active window; it should stay 0 (for checks).</summary>
    internal int Activations => _activations;

    /// <summary>How many times Windows was kept from making it the active window or giving it the keyboard (for checks).</summary>
    internal int ActivationsRefused => _refusals?.Count ?? 0;

    internal int LineCount => Lines.Children.Count;

    internal bool IsLockedNow => _locked;

    /// <summary>Shows it where she left it, without taking the keyboard from the game.</summary>
    public void Open()
    {
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        CaptureExclusion = ChatWindowNative.KeepOutOfCaptures(_hwnd);
        var spot = MoveToSavedSpot();
        ApplyLook();
        ApplyLocked();
        Render();
        Show();

        // Showing it can move it a little when its screen's scaling differs from the main screen's.
        var rect = ChatWindowNative.WindowRect(_hwnd);
        if (rect.Left != spot.Left || rect.Top != spot.Top || rect.Width != spot.Width || rect.Height != spot.Height)
        {
            ChatWindowNative.Place(_hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
        }

        if (!CaptureExclusion.KeptOut)
        {
            CaptureExclusion = ChatWindowNative.KeepOutOfCaptures(_hwnd);
        }

        if (CaptureExclusion.KeptOut)
        {
            _logger.LogInformation("Chat window is left out of screen captures and screenshots.");
        }
        else
        {
            _logger.LogInformation(
                "Windows didn't leave the chat window out of screen captures (error {Error}, display affinity {Affinity}).",
                CaptureExclusion.Error,
                CaptureExclusion.ReadBack);
        }

        ApplyViewers();
        QueueWhere();
    }

    /// <summary>Locked: clicks go through and only the chat shows. Unlocked: the toolbar, frame and edges show.</summary>
    public void SetLocked(bool locked)
    {
        if (_locked == locked || _closed) return;
        _locked = locked;
        ApplyLocked();
    }

    public void SetLockHint(string hint)
    {
        if (!_closed) LockHint.Text = hint;
    }

    /// <summary>
    /// Her viewer count while she's live (0.11.0), small at the top. Null hides it. It shows only while Windows leaves the
    /// window out of screen captures, so the number never reaches her stream.
    /// </summary>
    public void SetViewers(string? text)
    {
        if (_closed) return;
        _viewerText = string.IsNullOrEmpty(text) ? null : text;
        ApplyViewers();
    }

    /// <summary>The viewer count it shows, or null (for checks).</summary>
    internal string? ViewersShown => ViewersLine.Visibility == Visibility.Visible ? ViewersText.Text : null;

    private void ApplyViewers()
    {
        var text = CaptureExclusion?.KeptOut == true ? _viewerText : null;
        ViewersText.Text = text ?? string.Empty;
        AutomationProperties.SetName(ViewersLine, text ?? string.Empty);
        ViewersLine.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);

        // A button let go over the game doesn't always reach this window (it's never the active one), so WPF can
        // think a scroll bar or slider is still held. Let go of it once the mouse is back.
        if (_drag is null && Mouse.Captured is Visual captured && IsAncestorOf(captured) && !ChatWindowNative.IsPrimaryButtonDown())
        {
            Mouse.Capture(null);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            SaveLook();
        }

        EndDrag(save: false);
        _dragTimer.Stop();
        _feed.Changed -= OnFeedChanged;
        _emotes.Loaded -= OnEmoteLoaded;
        _emotes.Dispose();
        ChatWindowNative.EndRefusingActivation(_hwnd);
        if (ActivationsRefused > 0)
        {
            _logger.LogInformation("Kept the chat window from becoming the active window or taking the keyboard {Count} times.", ActivationsRefused);
        }

        _logger.LogInformation(
            "Chat window closed. It drew chat {Renders} times, in {Milliseconds:F1} ms altogether.",
            _renders,
            _renderTime.TotalMilliseconds);
        base.OnClosed(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ChatWindowNative.SetExStyle(_hwnd, ChatWindowNative.WantedExStyle(ChatWindowNative.GetExStyle(_hwnd), _locked));

        // WS_EX_NOACTIVATE doesn't cover everything: moving onto a screen with other scaling would still make it the
        // active window within Stream Studio. This says no to that too.
        _refusals = ChatWindowNative.RefuseActivation(_hwnd, out var error);
        if (_refusals is null)
        {
            _logger.LogWarning("Couldn't keep Windows from making the chat window active (error {Error}).", error);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case ChatWindowNative.WmMouseActivate:
                // A click works, but never makes this the active window: the game keeps the keyboard.
                handled = true;
                return ChatWindowNative.MaNoActivate;
            case ChatWindowNative.WmWindowPosChanging:
                ChatWindowNative.AddNoActivate(lParam);
                break;
            case ChatWindowNative.WmStyleChanging when unchecked((int)wParam.ToInt64()) == ChatWindowNative.GwlExStyle:
                ChatWindowNative.KeepExStyle(lParam, _locked);
                break;
            case ChatWindowNative.WmActivate when (wParam.ToInt64() & 0xFFFF) != ChatWindowNative.WaInactive:
                _activations++;
                _logger.LogWarning("The chat window was made the active window ({Count} so far).", _activations);
                break;
            case ChatWindowNative.WmDisplayChange:
                // A screen was plugged in, taken away or changed: Windows may have moved the window to another one.
                QueueWhere();
                break;
        }

        return 0;
    }

    /// <summary>Works out which screen it's on a moment later, once whatever opened or moved it has finished.</summary>
    private void QueueWhere()
    {
        if (_whereQueued || _closed) return;
        _whereQueued = true;
        _ = Dispatcher.InvokeAsync(UpdateWhere, DispatcherPriority.Background);
    }

    private void UpdateWhere()
    {
        _whereQueued = false;
        if (_closed || _hwnd == 0) return;
        var keptOut = CaptureExclusion?.KeptOut == true;
        ChatWindowScreen where;
        try
        {
            where = new ChatWindowScreen(keptOut, ChatWindowNative.ScreenIds(_hwnd));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't tell which screen the chat window is on");
            where = new ChatWindowScreen(keptOut, []);
        }

        if (where.Equals(_where)) return;
        _where = where;
        WhereChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Puts the window where she left it, fully on one screen, in that screen's pixels.</summary>
    private (int Left, int Top, int Width, int Height) MoveToSavedSpot()
    {
        var screens = ChatWindowNative.Screens();
        var bounds = screens.Select(s => s.Bounds).ToList();
        var spot = WindowPlacementMath.ChatWindow(_settings.Current.ChatWindow.Placement, bounds, screens.Count > 0 ? screens[0].Scale : 1);
        var screen = screens.MaxBy(s => Overlap(spot, s.Bounds));
        if (screen is not null)
        {
            spot = WindowPlacementMath.FitInside(
                new WindowPlacement
                {
                    Left = spot.Left,
                    Top = spot.Top,
                    Width = Math.Max(spot.Width, Math.Ceiling(WindowPlacementMath.ChatWindowMinWidth * screen.Scale)),
                    Height = Math.Max(spot.Height, Math.Ceiling(WindowPlacementMath.ChatWindowMinHeight * screen.Scale)),
                },
                screen.Bounds);
        }

        var place = Round(spot);

        // Twice: moving onto a screen with other scaling makes WPF resize the window for it, and the second puts it
        // exactly where it was.
        ChatWindowNative.Place(_hwnd, place.Left, place.Top, place.Width, place.Height);
        ChatWindowNative.Place(_hwnd, place.Left, place.Top, place.Width, place.Height);
        return place;
    }

    private void ApplyLocked()
    {
        if (_hwnd != 0)
        {
            ChatWindowNative.SetExStyle(_hwnd, ChatWindowNative.WantedExStyle(ChatWindowNative.GetExStyle(_hwnd), _locked));
        }

        var unlocked = _locked ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = unlocked;
        Outline.Visibility = unlocked;
        Edges.Visibility = unlocked;
        Root.Cursor = _locked ? null : Cursors.SizeAll;

        // Hidden, not disabled, so a locked window can still be scrolled to the newest message.
        Scroller.VerticalScrollBarVisibility = _locked ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        ApplyBackdrop();
        if (_locked)
        {
            EndDrag(save: true);
            if (Mouse.Captured is Visual captured && IsAncestorOf(captured))
            {
                Mouse.Capture(null);
            }

            if (_feed.Follow()) Render();
            Scroller.ScrollToEnd();
        }

        UpdatePill(_feed.Messages);
    }

    private void ApplyLook()
    {
        _applyingSlider = true;
        try
        {
            SeeThrough.Value = _background;
        }
        finally
        {
            _applyingSlider = false;
        }

        BackgroundValue.Text = ChatWindowPresenter.BackgroundPercent(_background).ToString(CultureInfo.CurrentCulture) + "%";
        SmallerText.IsEnabled = _textSize > ChatWindowSettings.MinTextSize;
        BiggerText.IsEnabled = _textSize < ChatWindowSettings.MaxTextSize;
        StatusLine.FontSize = Math.Max(ChatWindowSettings.MinTextSize, Math.Round(_textSize * 0.85));
        ApplyBackdrop();
    }

    /// <summary>
    /// The see-through background. Unlocked, it's never fully clear, because Windows lets clicks through clear pixels
    /// and she needs to grab it.
    /// </summary>
    private void ApplyBackdrop()
    {
        var alpha = (byte)Math.Clamp((int)Math.Round(_background * 255), _locked ? 0 : 1, 255);
        Backdrop.Background = Frozen(Color.FromArgb(alpha, 0x11, 0x10, 0x18));
    }

    private void OnFeedChanged(object? sender, EventArgs e) => QueueRender();

    private void OnEmoteLoaded(object? sender, EventArgs e) => _feed.RequestRedraw();

    /// <summary>Draws on the window's thread once, however many changes came in meanwhile.</summary>
    private void QueueRender()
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

    /// <summary>
    /// Makes the window show the feed's messages, oldest at the top. A message already showing keeps its drawing; only
    /// new ones (or ones whose emote pictures just arrived) are built.
    /// </summary>
    private void Render()
    {
        if (_closed) return;
        var started = Stopwatch.GetTimestamp();
        var messages = _feed.Messages;
        var wanted = new List<TextBlock>(messages.Shown.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages.Shown)
        {
            var key = ChatWindowPresenter.Key(message);
            if (!keys.Add(key)) continue;
            if (!_lines.TryGetValue(key, out var block) || PicturesArrived(key))
            {
                var (built, waiting) = Build(ChatWindowPresenter.Line(message));
                block = built;
                _lines[key] = block;
                if (waiting is null)
                {
                    _waiting.Remove(key);
                }
                else
                {
                    _waiting[key] = waiting;
                }
            }

            wanted.Add(block);
        }

        if (_lines.Count > keys.Count)
        {
            foreach (var key in _lines.Keys.Where(k => !keys.Contains(k)).ToList())
            {
                _lines.Remove(key);
                _waiting.Remove(key);
            }
        }

        Arrange(wanted);
        var status = _feed.Status;
        StatusLine.Text = status ?? string.Empty;
        StatusLine.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePill(messages);
        if (messages.Following) Scroller.ScrollToEnd();
        _renders++;
        _renderTime += Stopwatch.GetElapsedTime(started);
    }

    /// <summary>
    /// A line drawn before all its emote pictures were here, and none of them is still on its way: it's drawn again, so
    /// the pictures that arrived show and any that had to wait for room are asked for again.
    /// </summary>
    private bool PicturesArrived(string key) => _waiting.TryGetValue(key, out var urls) && !urls.Any(_emotes.IsLoading);

    /// <summary>Puts the lines in order with as few changes as it can: usually one added at the bottom and one gone from the top.</summary>
    private void Arrange(List<TextBlock> wanted)
    {
        var children = Lines.Children;
        var keep = new HashSet<UIElement>(wanted);
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(children[i])) children.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], wanted[i])) continue;
            var at = children.IndexOf(wanted[i]);
            if (at >= 0) children.RemoveAt(at);
            children.Insert(i, wanted[i]);
        }
    }

    /// <summary>
    /// One message, built from plain text runs: nothing in it is read as markup, and nothing is clickable. Emotes show
    /// their picture once it's here, a blank space of the same size while it's on its way, and their words when it
    /// can't load. When too many pictures are on their way already, the words show for now and the picture is asked
    /// for again when the line is next drawn (one of those pictures arriving draws it).
    /// </summary>
    private (TextBlock Block, string[]? Waiting) Build(ChatWindowLine line)
    {
        var size = _textSize;
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            Margin = new Thickness(0, 0, 0, Math.Round(size * 0.3)),
            Focusable = false,
        };
        var inlines = block.Inlines;
        foreach (var badge in line.Badges)
        {
            inlines.Add(Badge(badge, size));
            inlines.Add(new Run(" "));
        }

        var nameBrush = NameBrush(line.NameColor);
        inlines.Add(new Run(line.Name) { FontWeight = FontWeights.Bold, Foreground = nameBrush });
        inlines.Add(new Run(line.IsAction ? " " : ": "));

        List<string>? waiting = null;
        var emoteSize = Math.Round(size * 1.6);
        foreach (var part in line.Parts)
        {
            if (part.EmoteUrl is { } url)
            {
                if (!_emotes.TryGet(url, out var picture))
                {
                    _ = _emotes.LoadAsync(url);
                    if (_emotes.IsLoading(url))
                    {
                        (waiting ??= []).Add(url);
                        inlines.Add(new InlineUIContainer(new Border { Width = emoteSize, Height = emoteSize })
                        {
                            BaselineAlignment = BaselineAlignment.Center,
                        });
                        continue;
                    }

                    // Not loading and not known means there wasn't room: its words show until it's asked for again.
                    if (!_emotes.TryGet(url, out picture)) (waiting ??= []).Add(url);
                }

                if (picture is not null)
                {
                    var image = new Image
                    {
                        Source = picture,
                        Height = emoteSize,
                        MaxWidth = emoteSize * 3,
                        Stretch = Stretch.Uniform,
                        Focusable = false,
                    };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    AutomationProperties.SetName(image, part.Text);
                    inlines.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
                    continue;
                }
            }

            var run = new Run(part.Text);
            if (line.IsAction)
            {
                run.FontStyle = FontStyles.Italic;
                run.Foreground = nameBrush;
            }

            inlines.Add(run);
        }

        return (block, waiting?.ToArray());
    }

    private static InlineUIContainer Badge(ChatBadgeView badge, double size)
    {
        var label = new TextBlock
        {
            Text = badge.Label,
            FontSize = Math.Max(9, Math.Round(size * 0.66)),
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
        };
        var box = new Border
        {
            Background = BadgeBrushes.GetValueOrDefault(badge.Kind, OtherBadge),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 0),
            Child = label,
        };
        AutomationProperties.SetName(box, badge.Spoken);
        return new InlineUIContainer(box) { BaselineAlignment = BaselineAlignment.Center };
    }

    private SolidColorBrush NameBrush(string hex)
    {
        if (_brushes.TryGetValue(hex, out var brush)) return brush;
        if (_brushes.Count >= BrushCacheLimit) _brushes.Clear();
        brush = TryParseColor(hex, out var color) ? Frozen(color) : TextBrush;
        _brushes[hex] = brush;
        return brush;
    }

    private static bool TryParseColor(string hex, out Color color)
    {
        color = default;
        if (hex.Length != 7 || hex[0] != '#') return false;
        if (!byte.TryParse(hex.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(hex.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(hex.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        color = Color.FromRgb(r, g, b);
        return true;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b) => Frozen(Color.FromRgb(r, g, b));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Emote pictures are unpacked on the window's thread, so no other thread needs WPF.</summary>
    private Task<BitmapSource?> DecodeAsync(byte[] bytes)
    {
        var dispatcher = Dispatcher;
        if (_closed || dispatcher.HasShutdownStarted) return Task.FromResult<BitmapSource?>(null);
        return dispatcher.InvokeAsync<BitmapSource?>(() => Decode(bytes), DispatcherPriority.Background).Task;
    }

    /// <summary>The first frame of a small PNG as a plain picture of its own, or null when it isn't one.</summary>
    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is <= 0 or > EmoteImagePolicy.MaxPixels || frame.PixelHeight is <= 0 or > EmoteImagePolicy.MaxPixels) return null;
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            var picture = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void UpdatePill(ChatWindowMessages messages)
    {
        var unseen = messages.Unseen;
        var show = !_locked && !messages.Following && unseen > 0;
        NewMessages.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) NewMessages.Content = ChatPanelPresenter.NewMessages(unseen) + " \u2193";
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var atBottom = e.VerticalOffset >= Scroller.ScrollableHeight - 1;
        var userScroll = e.VerticalChange != 0 && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0;
        if (userScroll && !_locked)
        {
            if (atBottom)
            {
                if (_feed.Follow()) Render();
            }
            else
            {
                _feed.Hold();
            }

            UpdatePill(_feed.Messages);
        }
        else if (_feed.Messages.Following && !atBottom)
        {
            Scroller.ScrollToEnd();
        }
    }

    private void OnNewMessagesClick(object sender, RoutedEventArgs e)
    {
        if (_feed.Follow()) Render();
        Scroller.ScrollToEnd();
        UpdatePill(_feed.Messages);
    }

    private void OnClipClick(object sender, RoutedEventArgs e) => ClipClicked?.Invoke(this, EventArgs.Empty);

    /// <summary>Shows how the last clip went on the Clip button (null puts it back to "Clip").</summary>
    public void SetClipState(bool busy, string? text)
    {
        if (_closed) return;
        ClipButton.IsEnabled = !busy;
        ClipText.Text = text ?? "Clip";
    }

    private void OnLockClick(object sender, RoutedEventArgs e) => LockClicked?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseClicked?.Invoke(this, EventArgs.Empty);

    private void OnBackgroundChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _applyingSlider || _closed) return;
        _background = Math.Round(Math.Clamp(e.NewValue, ChatWindowSettings.MinBackground, ChatWindowSettings.MaxBackground), 2);
        BackgroundValue.Text = ChatWindowPresenter.BackgroundPercent(_background).ToString(CultureInfo.CurrentCulture) + "%";
        ApplyBackdrop();
        ScheduleSave();
    }

    private void OnSmallerClick(object sender, RoutedEventArgs e) => ChangeTextSize(-1);

    private void OnBiggerClick(object sender, RoutedEventArgs e) => ChangeTextSize(1);

    private void ChangeTextSize(int direction)
    {
        var next = ChatWindowPresenter.TextSizeStep(_textSize, direction);
        if (next == _textSize || _closed) return;
        _textSize = next;
        _lines.Clear();
        _waiting.Clear();
        ApplyLook();
        Render();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveLook();
    }

    private void SaveLook()
    {
        var background = _background;
        var size = _textSize;
        var saved = _settings.Current.ChatWindow;
        if (saved.Background == background && saved.TextSize == size) return;
        try
        {
            _settings.Update(s =>
            {
                s.ChatWindow.Background = background;
                s.ChatWindow.TextSize = size;
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't save how the chat window looks");
        }
    }

    private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked || _closed || _hwnd == 0 || _drag is not null) return;
        var edges = (e.OriginalSource as FrameworkElement)?.Tag is string tag && Enum.TryParse<ResizeEdges>(tag, out var parsed)
            ? parsed
            : ResizeEdges.None;
        BeginDrag(edges, PressPoint(e));
        e.Handled = true;
    }

    /// <summary>
    /// Where she pressed the button, in screen pixels. WPF gives the spot from the press itself, not where the mouse
    /// is now, which may be further along if she was quick or the window was busy.
    /// </summary>
    private ChatWindowNative.NativePoint PressPoint(MouseButtonEventArgs e)
    {
        try
        {
            if (PresentationSource.FromVisual(Root) is not null)
            {
                var point = Root.PointToScreen(e.GetPosition(Root));
                return new ChatWindowNative.NativePoint { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) };
            }
        }
        catch (InvalidOperationException)
        {
        }

        return ChatWindowNative.Cursor();
    }

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (_drag is not null) Track();
    }

    private void OnRootMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        EndDrag(save: true);
        e.Handled = true;
    }

    private void OnDragTick(object? sender, EventArgs e) => Track();

    private void BeginDrag(ResizeEdges edges, ChatWindowNative.NativePoint press)
    {
        var rect = ChatWindowNative.WindowRect(_hwnd);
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
        Root.CaptureMouse();
        _dragTimer.Start();
    }

    /// <summary>
    /// Follows the mouse while she drags or resizes. The window is moved by hand because it never becomes the active
    /// window, and Windows' own dragging would make it active (taking the keyboard from the game).
    /// </summary>
    private void Track()
    {
        if (_drag is not { } drag || _closed) return;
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
        var rect = ChatWindowNative.WindowRect(_hwnd);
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
        var screen = ScreenAt(drag.Screens, cursor.X, cursor.Y)?.Bounds;
        var (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, rect.Width, rect.Height, screen);
        if (left == rect.Left && top == rect.Top) return;
        var dpi = ChatWindowNative.Dpi(_hwnd);
        ChatWindowNative.Move(_hwnd, left, top);
        var newDpi = ChatWindowNative.Dpi(_hwnd);
        if (dpi == newDpi || dpi == 0 || newDpi == 0) return;

        // It moved onto a screen with other scaling, so it was resized for that screen wherever Windows suggested. Put it
        // back under the mouse straight away, so where it ends up doesn't depend on how fast the mouse moved.
        var width = ChatWindowDrag.Rescale(rect.Width, dpi, newDpi);
        var height = ChatWindowDrag.Rescale(rect.Height, dpi, newDpi);
        (left, top) = ChatWindowDrag.Follow(cursor.X, cursor.Y, drag.FractionX, drag.FractionY, width, height, screen);
        var now = ChatWindowNative.WindowRect(_hwnd);
        if (now.Left != left || now.Top != top || now.Width != width || now.Height != height)
        {
            ChatWindowNative.MoveAndSize(_hwnd, left, top, width, height);
        }
    }

    /// <summary>Moves the edges she grabbed.</summary>
    private void Resize(Drag drag, ChatWindowNative.NativePoint cursor, ChatWindowNative.NativeRect rect)
    {
        var start = drag.StartRect;
        var dx = cursor.X - drag.Start.X;
        var dy = cursor.Y - drag.Start.Y;
        var scale = ChatWindowNative.Scale(_hwnd);
        var minWidth = (int)Math.Ceiling(WindowPlacementMath.ChatWindowMinWidth * scale);
        var minHeight = (int)Math.Ceiling(WindowPlacementMath.ChatWindowMinHeight * scale);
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
            ChatWindowNative.MoveAndSize(_hwnd, l, t, r - l, btm - t);
        }
    }

    private void EndDrag(bool save)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        _dragTimer.Stop();
        if (Root.IsMouseCaptured) Root.ReleaseMouseCapture();
        if (!save || _closed || _hwnd == 0) return;

        // Where the mouse is now: the timer can see the button let go before the last moves of the mouse were followed.
        FollowMouse(drag);
        KeepOnScreen();
        SavePlacement();
        QueueWhere();
    }

    /// <summary>After a drag the window rests fully on one screen: the one most of it is on.</summary>
    private void KeepOnScreen()
    {
        var rect = ChatWindowNative.WindowRect(_hwnd);
        var screens = ChatWindowNative.Screens();
        if (screens.Count == 0 || rect.Width <= 0 || rect.Height <= 0) return;
        var spot = Round(WindowPlacementMath.ChatWindow(Placement(rect), screens.Select(s => s.Bounds).ToList(), screens[0].Scale));
        if (spot.Left != rect.Left || spot.Top != rect.Top || spot.Width != rect.Width || spot.Height != rect.Height)
        {
            ChatWindowNative.MoveAndSize(_hwnd, spot.Left, spot.Top, spot.Width, spot.Height);
        }
    }

    private void SavePlacement()
    {
        var rect = ChatWindowNative.WindowRect(_hwnd);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (_settings.Current.ChatWindow.Placement is { } saved
            && saved.Left == rect.Left && saved.Top == rect.Top && saved.Width == rect.Width && saved.Height == rect.Height)
        {
            return;
        }

        try
        {
            _settings.Update(s => s.ChatWindow.Placement = Placement(rect));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember where the chat window is");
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
