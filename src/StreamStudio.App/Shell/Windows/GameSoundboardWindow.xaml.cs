using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Sounds;

namespace StreamStudio.App.Shell.Windows;

/// <summary>
/// The pop-out soundboard (0.10.0): her sound buttons in a small window on top of her game. A click plays the sound the
/// same way the Soundboard page does. Like the chat window over a game, it never becomes the active window, so the game
/// keeps the keyboard (that's why it moves itself while she drags it instead of using Windows' own window dragging); it
/// isn't in Alt+Tab or on the taskbar; and it's left out of screen captures, so viewers don't see it. It only draws when
/// something it shows changes: while she tests her keys, that's the countdown, once a second.
/// </summary>
internal sealed partial class GameSoundboardWindow : Window
{
    /// <summary>How long a sound's button lights up after she clicks it.</summary>
    private static readonly TimeSpan PlayingLength = TimeSpan.FromMilliseconds(350);

    /// <summary>How often the test's countdown is worked out again (only while she's testing).</summary>
    private static readonly TimeSpan CountdownTick = TimeSpan.FromSeconds(1);

    private const string PlayingTag = "playing";
    private const int ShadeCacheLimit = 64;

    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji");
    private static readonly SolidColorBrush KeyBrush = Frozen(Parse(SoundboardWindowPresenter.KeyColor));

    private readonly SoundboardWindowModel _model;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly PopOutWindowBehavior _pop;
    private readonly DispatcherTimer _playingTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly Dictionary<string, (Brush Fill, Brush Border)> _shades = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openGroups = new(StringComparer.Ordinal);
    private readonly List<Button> _visibleSoundButtons = [];
    private readonly Style _toolButton;
    private readonly Style _accentButton;
    private readonly Style _soundButton;
    private nint _hwnd;
    private int _renderQueued;
    private volatile bool _closed;
    private long _renders;
    private int _activations;
    private int _plays;
    private ActivationRefusals? _refusals;
    private SoundboardWindowView? _shown;
    private Button? _playing;

    public GameSoundboardWindow(SoundboardWindowModel model, ISettingsService settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        _model = model;
        _settings = settings;
        _logger = logger;

        InitializeComponent();
        _toolButton = (Style)Resources["ToolButton"];
        _accentButton = (Style)Resources["AccentButton"];
        _soundButton = (Style)Resources["SoundButton"];
        TitleText.Text = SoundboardWindowPresenter.Title;
        StopAllText.Text = SoundboardWindowPresenter.StopAllLabel;
        AutomationProperties.SetName(StopAllButton, SoundboardWindowPresenter.StopAllName);
        AutomationProperties.SetName(CloseButton, SoundboardWindowPresenter.CloseName);
        _model.Changed += OnModelChanged;
        _pop = new PopOutWindowBehavior(
            Root,
            Dispatcher,
            () => _hwnd,
            () => _closed,
            new PopOutWindowKind(
                "soundboard window",
                WindowPlacementMath.SoundboardWindowMinWidth,
                WindowPlacementMath.SoundboardWindowMinHeight,
                WindowPlacementMath.SoundboardWindow,
                s => s.Current.SoundboardWindow.Placement,
                (s, placement) => s.Update(x => x.SoundboardWindow.Placement = placement)),
            settings,
            logger);
        _playingTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = PlayingLength };
        _playingTimer.Tick += OnPlayingTick;
        _countdownTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = CountdownTick };
        _countdownTimer.Tick += OnCountdownTick;
        SourceInitialized += OnSourceInitialized;
    }

    /// <summary>She pressed the close button.</summary>
    public event EventHandler? CloseClicked;

    /// <summary>The window's handle, once it has one (for checks).</summary>
    internal nint Handle => _hwnd;

    /// <summary>What Windows said about leaving the window out of screen captures.</summary>
    internal CaptureExclusion? CaptureExclusion { get; private set; }

    /// <summary>How many times it was drawn (for checks): only when something it shows changed.</summary>
    internal long Renders => _renders;

    /// <summary>How many sounds were played from it (for checks).</summary>
    internal int Plays => _plays;

    /// <summary>How many times Windows made it the active window; it should stay 0 (for checks).</summary>
    internal int Activations => _activations;

    /// <summary>How many times Windows was kept from making it the active window or giving it the keyboard (for checks).</summary>
    internal int ActivationsRefused => _refusals?.Count ?? 0;

    /// <summary>The buttons of the sounds showing (for checks).</summary>
    internal IReadOnlyList<Button> SoundButtonsShowing => _visibleSoundButtons;

    /// <summary>Shows it where she left it, without taking the keyboard from the game.</summary>
    public void Open()
    {
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        CaptureExclusion = ChatWindowNative.KeepOutOfCaptures(_hwnd);
        var spot = _pop.MoveToSavedSpot();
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
            _logger.LogInformation("Soundboard window is left out of screen captures and screenshots.");
        }
        else
        {
            _logger.LogInformation(
                "Windows didn't leave the soundboard window out of screen captures (error {Error}, display affinity {Affinity}).",
                CaptureExclusion.Error,
                CaptureExclusion.ReadBack);
        }
    }

    /// <summary>Plays a sound as if she clicked its button (for checks).</summary>
    internal bool ClickSound(int index)
    {
        if (_closed || index < 0 || index >= _visibleSoundButtons.Count) return false;
        var button = _visibleSoundButtons[index];
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        return true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);

        // A button let go over the game doesn't always reach this window (it's never the active one), so WPF can
        // think the scroll bar is still held. Let go of it once the mouse is back.
        if (!_pop.IsDragging && Mouse.Captured is Visual captured && IsAncestorOf(captured) && !ChatWindowNative.IsPrimaryButtonDown())
        {
            Mouse.Capture(null);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _pop.Stop();
        _playingTimer.Stop();
        _countdownTimer.Stop();
        _model.Changed -= OnModelChanged;
        ChatWindowNative.EndRefusingActivation(_hwnd);
        if (ActivationsRefused > 0)
        {
            _logger.LogInformation("Kept the soundboard window from becoming the active window or taking the keyboard {Count} times.", ActivationsRefused);
        }

        _logger.LogInformation("Soundboard window closed. It was drawn {Renders} times and played {Plays} sounds.", _renders, _plays);
        base.OnClosed(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ChatWindowNative.SetExStyle(_hwnd, ChatWindowNative.WantedExStyle(ChatWindowNative.GetExStyle(_hwnd), locked: false));

        // WS_EX_NOACTIVATE doesn't cover everything: moving onto a screen with other scaling would still make it the
        // active window within Stream Studio. This says no to that too.
        _refusals = ChatWindowNative.RefuseActivation(_hwnd, out var error);
        if (_refusals is null)
        {
            _logger.LogWarning("Couldn't keep Windows from making the soundboard window active (error {Error}).", error);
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
                // Clicks always land on it: it's never see-through to the mouse.
                ChatWindowNative.KeepExStyle(lParam, locked: false);
                break;
            case ChatWindowNative.WmActivate when (wParam.ToInt64() & 0xFFFF) != ChatWindowNative.WaInactive:
                _activations++;
                _logger.LogWarning("The soundboard window was made the active window ({Count} so far).", _activations);
                break;
        }

        return 0;
    }

    private void OnModelChanged(object? sender, EventArgs e) => QueueRender();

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

    /// <summary>Shows the model's view. Only the parts that changed are built again; nothing happens when none did.</summary>
    private void Render()
    {
        if (_closed) return;
        var view = _model.View;
        var shown = _shown;
        if (view.Equals(shown)) return;
        _shown = view;
        _renders++;

        if (shown is null || !shown.Boards.SequenceEqual(view.Boards))
        {
            RenderBoards(view.Boards);
        }

        if (shown is null || shown.BoardId != view.BoardId || !shown.Sounds.SequenceEqual(view.Sounds) || !shown.Groups.SequenceEqual(view.Groups))
        {
            RenderSounds(view);
        }

        if (shown is not null && shown.BoardId != view.BoardId)
        {
            Scroller.ScrollToTop();
        }

        if (shown?.Empty != view.Empty)
        {
            EmptyText.Text = view.Empty ?? string.Empty;
            EmptyText.Visibility = view.Empty is null ? Visibility.Collapsed : Visibility.Visible;
        }

        if (shown?.KeysStatus != view.KeysStatus)
        {
            KeysStatusText.Text = view.KeysStatus;
        }

        if (shown is null || shown.ShowsTest != view.ShowsTest || shown.TestLabel != view.TestLabel || shown.Testing != view.Testing)
        {
            TestButton.Visibility = view.ShowsTest ? Visibility.Visible : Visibility.Collapsed;
            TestText.Text = view.TestLabel;
            TestButton.Style = view.Testing ? _accentButton : _toolButton;
            AutomationProperties.SetName(TestButton, view.TestLabel);
        }

        // The countdown only ticks while she's testing.
        if (view.Testing)
        {
            if (!_countdownTimer.IsEnabled) _countdownTimer.Start();
        }
        else
        {
            _countdownTimer.Stop();
        }
    }

    private void RenderBoards(IReadOnlyList<SoundboardTabView> boards)
    {
        BoardTabs.Children.Clear();
        BoardTabs.Visibility = boards.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (boards.Count <= 1) return;
        foreach (var board in boards)
        {
            // Names are only ever plain text.
            var tab = new Button
            {
                Style = board.Selected ? _accentButton : _toolButton,
                Margin = new Thickness(0, 0, 4, 4),
                Content = new TextBlock { Text = board.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 },
            };
            AutomationProperties.SetName(tab, board.Name);
            var id = board.Id;
            tab.Click += (_, _) => OnBoardClick(id);
            BoardTabs.Children.Add(tab);
        }
    }

    private void RenderSounds(SoundboardWindowView view)
    {
        if (_playing is not null)
        {
            _playingTimer.Stop();
            _playing = null;
        }

        SoundButtons.Children.Clear();
        SoundGroups.Children.Clear();
        _visibleSoundButtons.Clear();
        foreach (var group in view.Groups)
        {
            var groupSounds = view.Sounds.Where(s => s.GroupId == group.Id).ToList();
            var open = _openGroups.Contains(group.Id);
            var (fill, border) = Shade(group.Color);
            var header = new Button
            {
                Style = _toolButton,
                Background = fill,
                BorderBrush = border,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4),
                Content = $"{(open ? "▾" : "▸")} {group.Name} ({groupSounds.Count})",
            };
            AutomationProperties.SetName(header, $"{group.Name}, {groupSounds.Count} sounds, {(open ? "collapse" : "expand")}");
            header.Click += (_, _) =>
            {
                if (!_openGroups.Add(group.Id)) _openGroups.Remove(group.Id);
                RenderSounds(_model.View);
            };
            SoundGroups.Children.Add(header);
            if (open)
            {
                var panel = new WrapPanel();
                foreach (var sound in groupSounds)
                {
                    var button = SoundButton(sound);
                    panel.Children.Add(button);
                    _visibleSoundButtons.Add(button);
                }
                SoundGroups.Children.Add(panel);
            }
        }
        foreach (var sound in view.Sounds.Where(s => s.GroupId is null))
        {
            var button = SoundButton(sound);
            SoundButtons.Children.Add(button);
            _visibleSoundButtons.Add(button);
        }
    }

    /// <summary>A sound's button: its emoji, name and key as plain text, on its colour.</summary>
    private Button SoundButton(SoundButtonView sound)
    {
        var (fill, border) = Shade(sound.Color);
        var words = new StackPanel();
        words.Children.Add(new TextBlock
        {
            Text = sound.Emoji,
            FontFamily = EmojiFont,
            FontSize = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        words.Children.Add(new TextBlock
        {
            Text = sound.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 34,
            Margin = new Thickness(0, 2, 0, 0),
        });
        words.Children.Add(new TextBlock
        {
            Text = sound.Keys,
            FontSize = 10.5,
            Foreground = KeyBrush,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        });

        var button = new Button
        {
            Style = _soundButton,
            Background = fill,
            BorderBrush = border,
            Content = words,
        };
        AutomationProperties.SetName(button, sound.Name);
        var id = sound.Id;
        button.Click += (_, _) => OnSoundClick(button, id);
        return button;
    }

    /// <summary>The button's colours, made once per colour.</summary>
    private (Brush Fill, Brush Border) Shade(string color)
    {
        if (_shades.TryGetValue(color, out var cached)) return cached;
        if (_shades.Count >= ShadeCacheLimit) _shades.Clear();
        var (top, bottom, edge) = SoundboardWindowPresenter.Shades(color);
        var fill = new LinearGradientBrush(Parse(top), Parse(bottom), 90);
        fill.Freeze();
        var shade = ((Brush)fill, (Brush)Frozen(Parse(edge)));
        _shades[color] = shade;
        return shade;
    }

    private static Color Parse(string hex)
    {
        var rgb = Convert.ToInt32(hex[1..], 16);
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnSoundClick(Button button, string id)
    {
        if (_closed) return;
        try
        {
            if (!_model.Play(id)) return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't play a sound from the soundboard window");
            return;
        }

        _plays++;

        // A short light-up that says it played; it isn't animated.
        if (_playing is not null && !ReferenceEquals(_playing, button)) _playing.Tag = null;
        _playing = button;
        button.Tag = PlayingTag;
        _playingTimer.Stop();
        _playingTimer.Start();
    }

    private void OnPlayingTick(object? sender, EventArgs e)
    {
        _playingTimer.Stop();
        if (_playing is not null) _playing.Tag = null;
        _playing = null;
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (_closed) return;
        _model.Refresh();
    }

    private void OnBoardClick(string boardId)
    {
        if (_closed) return;
        _model.SelectBoard(boardId);
    }

    private void OnStopAllClick(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        try
        {
            _model.StopAll();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't stop the sounds from the soundboard window");
        }
    }

    private void OnTestClick(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        _model.ToggleTest();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseClicked?.Invoke(this, EventArgs.Empty);

    private void OnRootMouseDown(object sender, MouseButtonEventArgs e) => _pop.OnRootMouseDown(e);

    private void OnRootMouseMove(object sender, MouseEventArgs e) => _pop.OnRootMouseMove();

    private void OnRootMouseUp(object sender, MouseButtonEventArgs e) => _pop.OnRootMouseUp(e);
}
