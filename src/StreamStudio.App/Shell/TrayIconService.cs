using System.Drawing;
using System.IO;
using System.Windows.Threading;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Camera;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.Engine;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Studio;
using Forms = System.Windows.Forms;

namespace StreamStudio.App.Shell;

internal sealed class TrayIconService(
    IShellService shell,
    IRelayEngine relay,
    IObsController obs,
    ISettingsService settings,
    IStudioService studio,
    IStudioEvents events,
    IEngineSupervisor engine,
    IChatWindow chatWindow,
    ISoundboardWindow soundboardWindow,
    ICameraWindow cameraWindow,
    TimeProvider timeProvider,
    ILogger<TrayIconService> logger) : IHostedService, IDisposable
{
    private Forms.NotifyIcon? _icon;
    private Forms.ToolStripMenuItem? _liveItem;
    private Forms.ToolStripMenuItem? _brbItem;
    private Forms.ToolStripMenuItem? _soundboardItem;
    private Forms.ToolStripMenuItem? _cameraItem;
    private Forms.ToolStripMenuItem? _chatItem;
    private Forms.ToolStripMenuItem? _chatLockItem;
    private Icon? _normalIcon;
    private Icon? _liveIcon;
    private Icon? _problemIcon;
    private Icon? _currentIcon;
    private DateTimeOffset? _lastLiveBalloon;
    private readonly Dictionary<string, DateTimeOffset> _destinationBalloons = new(StringComparer.Ordinal);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await DispatchAsync(CreateIcon, cancellationToken);
        relay.StatusChanged += OnStatusChanged;
        obs.StatusChanged += OnStatusChanged;
        settings.Changed += OnStatusChanged;
        studio.Changed += OnStudioChanged;
        engine.StatusChanged += OnStatusChanged;
        engine.Notice += OnEngineNotice;
        chatWindow.Changed += OnChatWindowChanged;
        soundboardWindow.Changed += OnSoundboardWindowChanged;
        cameraWindow.Changed += OnCameraWindowChanged;
        settings.Changed += OnCameraWindowChanged;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        relay.StatusChanged -= OnStatusChanged;
        obs.StatusChanged -= OnStatusChanged;
        settings.Changed -= OnStatusChanged;
        studio.Changed -= OnStudioChanged;
        engine.StatusChanged -= OnStatusChanged;
        engine.Notice -= OnEngineNotice;
        chatWindow.Changed -= OnChatWindowChanged;
        soundboardWindow.Changed -= OnSoundboardWindowChanged;
        cameraWindow.Changed -= OnCameraWindowChanged;
        settings.Changed -= OnCameraWindowChanged;
        await DisposeOnUiAsync(cancellationToken);
    }

    /// <summary>
    /// A tray balloon. Ordinary news only shows when the window isn't in front (the window says it too); a problem
    /// (a shortcut that couldn't do its job, say) always shows, with a warning icon, because nothing else would say it.
    /// </summary>
    public void ShowBalloon(string title, string text, bool problem = false)
    {
        _ = DispatchLoggedAsync(() =>
        {
            if (!problem && (System.Windows.Application.Current.MainWindow as IMainWindowController)?.IsForeground == true) return;
            _icon?.ShowBalloonTip(5000, title, text.Length <= 255 ? text : text[..252] + "...", problem ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        });
    }

    private void CreateIcon()
    {
        _normalIcon = LoadIcon("StreamStudio.ico");
        _liveIcon = LoadIcon("StreamStudio-live.ico");
        _problemIcon = LoadIcon("StreamStudio-problem.ico");
        _icon = new Forms.NotifyIcon
        {
            Text = "Stream Studio — Ready",
            Icon = _normalIcon,
            Visible = true,
            ContextMenuStrip = BuildMenu()
        };
        _currentIcon = _normalIcon;
        _icon.DoubleClick += (_, _) => shell.ShowMainWindow();
        UpdateIcon();
        UpdateChatItems();
        UpdateSoundboardItem();
        UpdateCameraItem();
        logger.LogInformation("Tray icon is visible; WinForms tray context window created for process {ProcessId}.", Environment.ProcessId);
    }

    private Forms.ContextMenuStrip BuildMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Stream Studio", null, (_, _) => shell.ShowMainWindow());
        _liveItem = new Forms.ToolStripMenuItem("Open Go Live", null, async (_, _) => await ToggleLiveAsync());
        menu.Items.Add(_liveItem);
        menu.Items.Add("Stop all sounds", null, (_, _) => events.StopAllSounds());
        _soundboardItem = new Forms.ToolStripMenuItem(SoundboardWindowPresenter.TrayOpen, null, (_, _) => soundboardWindow.Toggle());
        menu.Items.Add(_soundboardItem);
        _cameraItem = new Forms.ToolStripMenuItem(CameraWindowPresenter.TrayOpen, null, (_, _) => cameraWindow.Toggle());
        menu.Items.Add(_cameraItem);
        _brbItem = new Forms.ToolStripMenuItem("Show \"Be right back\"", null, (_, _) => ToggleBrb()) { CheckOnClick = false };
        menu.Items.Add(_brbItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        _chatItem = new Forms.ToolStripMenuItem(ChatWindowPresenter.OpenLabel, null, (_, _) => ToggleChatWindow());
        menu.Items.Add(_chatItem);
        _chatLockItem = new Forms.ToolStripMenuItem(ChatWindowPresenter.UnlockLabel, null, (_, _) => chatWindow.SetLocked(!chatWindow.IsLocked)) { Visible = false };
        menu.Items.Add(_chatLockItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => shell.RequestQuit());
        return menu;
    }

    private void ToggleChatWindow()
    {
        if (chatWindow.IsOpen) chatWindow.Close();
        else chatWindow.Open();
    }

    private void UpdateChatItems()
    {
        if (_chatItem is null || _chatLockItem is null) return;
        var open = chatWindow.IsOpen;
        _chatItem.Text = open ? ChatWindowPresenter.CloseLabel : ChatWindowPresenter.OpenLabel;
        _chatLockItem.Text = chatWindow.IsLocked ? ChatWindowPresenter.UnlockLabel : ChatWindowPresenter.LockLabel;
        _chatLockItem.Visible = open;
    }

    private void UpdateSoundboardItem()
    {
        if (_soundboardItem is null) return;
        _soundboardItem.Text = soundboardWindow.IsOpen ? SoundboardWindowPresenter.TrayClose : SoundboardWindowPresenter.TrayOpen;
    }

    /// <summary>Only the built-in engine can draw the camera window; an open one can always be closed from here.</summary>
    private void UpdateCameraItem()
    {
        if (_cameraItem is null) return;
        var open = cameraWindow.IsOpen;
        _cameraItem.Text = open ? CameraWindowPresenter.TrayClose : CameraWindowPresenter.TrayOpen;
        _cameraItem.Visible = open || settings.Current.UsesBuiltInEngine();
    }

    private async Task ToggleLiveAsync()
    {
        try
        {
            if (CanToggleStreaming)
            {
                if (obs.Status.Streaming) await obs.StopStreamingAsync();
                else await obs.StartStreamingAsync();
            }
            else
            {
                shell.ShowMainWindow();
                shell.NavigateTo("/");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Stream toggle from the tray failed");
            if (settings.Current.UsesBuiltInEngine()) ShowBalloon("Streaming didn't change", Components.Studio.StudioUi.Describe(ex));
            else ShowBalloon("OBS needs attention", "Couldn't change streaming in OBS. Check OBS and try again.");
        }
    }

    /// <summary>The built-in engine always takes Go Live; her own OBS only when she lets Stream Studio start and stop it.</summary>
    private bool CanToggleStreaming => obs.Status.State == ObsConnectionState.Connected
        && (settings.Current.UsesBuiltInEngine() ? obs.Status.BuiltInEngine : settings.Current.Obs.ControlStreaming);

    private void ToggleBrb()
    {
        var screen = studio.Current.Screens.FirstOrDefault(s => s.Kind == ScreenKind.BeRightBack);
        if (screen is null) return;
        try { studio.Update(StudioAreas.Screens, s => StudioActions.ToggleScreen(s, screen.Id)); }
        catch (NotImplementedException) { }
    }

    private void OnStatusChanged(object? sender, EventArgs e) => _ = DispatchLoggedAsync(UpdateIcon);
    private void OnStudioChanged(object? sender, StudioChangedEventArgs e) => _ = DispatchLoggedAsync(UpdateIcon);
    private void OnChatWindowChanged(object? sender, EventArgs e) => _ = DispatchLoggedAsync(UpdateChatItems);
    private void OnSoundboardWindowChanged(object? sender, EventArgs e) => _ = DispatchLoggedAsync(UpdateSoundboardItem);
    private void OnCameraWindowChanged(object? sender, EventArgs e) => _ = DispatchLoggedAsync(UpdateCameraItem);

    // The banner in the window says it too; the balloon is for when the window is hidden or behind a game.
    private void OnEngineNotice(object? sender, EngineNotice notice)
    {
        if (!settings.Current.UsesBuiltInEngine() || !VideoEnginePresenter.WorthABalloon(notice)) return;
        ShowBalloon(VideoEnginePresenter.BalloonTitle(notice.Level), notice.Message);
    }

    private void UpdateIcon()
    {
        if (_icon is null) return;
        var status = relay.Status;
        var live = status.Phase == RelayPhase.Live;
        var problem = status.Phase == RelayPhase.Error
            || status.Destinations.Any(d => d.Phase == DestinationPhase.Retrying || d.LastError is not null)
            || (settings.Current.UsesBuiltInEngine() && engine.Status.State is BuiltInEngineState.Failed or BuiltInEngineState.Restarting);
        var nextIcon = live ? _liveIcon : problem ? _problemIcon : _normalIcon;
        if (nextIcon is not null && !ReferenceEquals(_currentIcon, nextIcon))
        {
            _icon.Icon = nextIcon;
            _currentIcon = nextIcon;
        }

        var liveText = LivePlatformText(status);
        _icon.Text = TrimTooltip(live ? "Stream Studio — " + liveText : problem ? "Stream Studio — Needs attention" : "Stream Studio — Ready");
        if (_liveItem is not null)
        {
            _liveItem.Text = CanToggleStreaming
                ? obs.Status.Streaming ? "End stream" : "Go live"
                : "Open Go Live";
        }

        if (_brbItem is not null) _brbItem.Checked = studio.Current.Screens.Any(s => s.Kind == ScreenKind.BeRightBack && s.Id == studio.Current.ActiveScreenId);
        var now = timeProvider.GetUtcNow();
        if (live && _lastLiveBalloon != status.LiveSince)
        {
            _lastLiveBalloon = status.LiveSince;
            ShowBalloon("You're live", liveText + ".");
        }

        foreach (var destination in status.Destinations.Where(d => d.Phase == DestinationPhase.Retrying))
        {
            if (!_destinationBalloons.TryGetValue(destination.Id, out var last) || now - last > TimeSpan.FromMinutes(2))
            {
                _destinationBalloons[destination.Id] = now;
                ShowBalloon(destination.DisplayName + " disconnected", destination.DisplayName + " disconnected — retrying…");
            }
        }
    }

    private static string LivePlatformText(RelayStatus status)
    {
        var names = status.Destinations.Where(d => d.Phase == DestinationPhase.Live).Select(d => d.DisplayName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count switch
        {
            0 => "Live",
            1 => "Live on " + names[0],
            2 => "Live on " + names[0] + " and " + names[1],
            _ => "Live on " + names.Count + " platforms"
        };
    }

    public static string LivePlatformTextForQuit(RelayStatus status)
    {
        var text = LivePlatformText(status);
        return text == "Live" ? "You're live. Quitting ends your stream everywhere." : "You're " + char.ToLowerInvariant(text[0]) + text[1..] + ". Quitting ends your stream everywhere.";
    }

    private static string TrimTooltip(string text) => text.Length <= 127 ? text : text[..124] + "...";

    private static Icon LoadIcon(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        return File.Exists(path) ? new Icon(path) : (Icon)SystemIcons.Application.Clone();
    }

    private Task DispatchLoggedAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return Task.CompletedTask;
        if (dispatcher.CheckAccess())
        {
            try { action(); }
            catch (Exception ex) { logger.LogWarning(ex, "Tray update failed"); }
            return Task.CompletedTask;
        }

        _ = dispatcher.BeginInvoke(() =>
        {
            try { action(); }
            catch (Exception ex) { logger.LogWarning(ex, "Tray update failed"); }
        });
        return Task.CompletedTask;
    }

    private static async Task DispatchAsync(Action action, CancellationToken cancellationToken)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (dispatcher.CheckAccess()) action();
        else await dispatcher.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken);
    }

    private async Task DisposeOnUiAsync(CancellationToken cancellationToken = default)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) DisposeOnUiThread();
        else await dispatcher.InvokeAsync(DisposeOnUiThread, DispatcherPriority.Normal, cancellationToken);
    }

    private void DisposeOnUiThread()
    {
        if (_icon is not null)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }

        _normalIcon?.Dispose();
        _liveIcon?.Dispose();
        _problemIcon?.Dispose();
        _normalIcon = null;
        _liveIcon = null;
        _problemIcon = null;
        _currentIcon = null;
    }

    public void Dispose()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) DisposeOnUiThread();
        else _ = dispatcher.BeginInvoke(DisposeOnUiThread);
    }
}
