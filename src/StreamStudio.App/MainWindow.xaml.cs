using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using StreamStudio.App.Shell;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;
using Forms = System.Windows.Forms;

namespace StreamStudio.App;

public partial class MainWindow : Window, IMainWindowController
{
    public const string DevToolsPortVariable = "STREAMSTUDIO_DEVTOOLS_PORT";
    private static readonly TimeSpan PageCleanupWait = TimeSpan.FromMilliseconds(250);

    // Where BlazorWebView serves the app from: it isn't a real server, the control answers every request in this origin itself.
    private const string AppHost = "0.0.0.1";

    private readonly IServiceProvider _services;
    private readonly AppPaths _paths;
    private readonly ISettingsService _settings;
    private readonly IRelayEngine _relay;
    private readonly IObsController? _obs;
    private readonly FileDropService _dropService;
    private readonly WpfAppVisibility? _visibility;
    private readonly CloseQuestions _closeQuestions;
    private readonly ILogger<MainWindow> _logger;
    private WebViewPreviewBridge? _previewBridge;
    private bool? _controlNewWindowHandlerRemoved;
    private bool _quitting;
    private ThemePreference _currentTheme;

    public bool IsForeground => IsActive;

    public MainWindow(IServiceProvider services)
    {
        _services = services;
        _paths = services.GetRequiredService<AppPaths>();
        _settings = services.GetRequiredService<ISettingsService>();
        _relay = services.GetRequiredService<IRelayEngine>();
        _obs = services.GetService<IObsController>();
        _dropService = (FileDropService)services.GetRequiredService<IFileDropService>();
        _visibility = services.GetService<WpfAppVisibility>();
        _closeQuestions = services.GetRequiredService<CloseQuestions>();
        _logger = services.GetRequiredService<ILogger<MainWindow>>();
        _currentTheme = _settings.Current.Theme;
        var settings = _settings;
        Components.Studio.StudioUi.BuiltInEngine = () => settings.Current.UsesBuiltInEngine();
        InitializeComponent();
        RestorePlacement();
        BlazorView.Services = services;
        BlazorView.BlazorWebViewInitializing += OnWebViewInitializing;
        BlazorView.BlazorWebViewInitialized += OnWebViewInitialized;
        BlazorView.UrlLoading += OnUrlLoading;
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += (_, _) => _previewBridge?.Dispose();
        StateChanged += (_, _) => UpdateVisibility();
        IsVisibleChanged += (_, _) => UpdateVisibility();
        _settings.Changed += OnSettingsChanged;
        UpdateVisibility();
    }

    private void UpdateVisibility() => _visibility?.Update(IsVisible && WindowState != WindowState.Minimized);

    public static bool IsWebView2RuntimeAvailable()
    {
        return WebViewRuntimeAvailability.IsAvailable(() => CoreWebView2Environment.GetAvailableBrowserVersionString());
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void RequestQuit() => BeginQuit();

    public void ApplyTheme(ThemePreference theme)
    {
        _currentTheme = theme;
        var dark = ResolveDark(theme);
        Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(dark ? "#111018" : "#F7F4FF"));
        if (PresentationSource.FromVisual(this) is HwndSource source) SetDarkTitleBar(source.Handle, dark);
        if (BlazorView.WebView?.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyTheme(_settings.Current.Theme);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var nextTheme = _settings.Current.Theme;
        if (nextTheme == _currentTheme || Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() => ApplyTheme(nextTheme));
    }

    private void RestorePlacement()
    {
        var screens = Forms.Screen.AllScreens.Select(s => new ScreenBounds(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Width, s.WorkingArea.Height)).ToList();
        var placement = WindowPlacementMath.Clamp(_settings.Current.Window, screens);
        Left = placement.Left;
        Top = placement.Top;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.Maximized) WindowState = WindowState.Maximized;
    }

    private void PersistPlacement()
    {
        // A window that was never shown (Stream Studio started in the tray) has no position to keep.
        if (RestoreBounds.IsEmpty) return;
        if (_settings.Current.Window is { } old && Math.Abs(old.Left - RestoreBounds.Left) < .5 && Math.Abs(old.Top - RestoreBounds.Top) < .5 && Math.Abs(old.Width - RestoreBounds.Width) < .5 && Math.Abs(old.Height - RestoreBounds.Height) < .5 && old.Maximized == (WindowState == WindowState.Maximized)) return;
        _settings.Update(s => s.Window = new WindowPlacement { Left = RestoreBounds.Left, Top = RestoreBounds.Top, Width = RestoreBounds.Width, Height = RestoreBounds.Height, Maximized = WindowState == WindowState.Maximized });
    }

    /// <summary>The X, Alt+F4 and the taskbar's "Close window": quit, keep running in the tray, or ask.</summary>
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        PersistPlacement();
        if (_quitting) return;
        e.Cancel = true;
        if (_closeQuestions.IsAsking) return;
        var live = _relay.Status.Phase == RelayPhase.Live;
        var step = CloseButtonPolicy.Decide(_settings.Current.CloseWindow, live);
        switch (step)
        {
            case CloseButtonStep.HideToTray:
                HideToTray();
                return;
            case CloseButtonStep.Quit:
                await QuitAsync(endStream: false);
                return;
        }

        // Asked straight away, so a second click on the X can't ask twice. The window can only be brought forward once
        // this Closing event is over: WPF refuses to show a window while it's closing.
        var question = _closeQuestions.AskAsync(step, step == CloseButtonStep.AskLive ? TrayIconService.LivePlatformTextForQuit(_relay.Status) : null);
        await Task.Yield();
        if (!_quitting && !question.IsCompleted) ShowAndActivate();
        var (answer, remember) = await question;
        if (_quitting) return;
        if (CloseButtonPolicy.ToRemember(step, answer, remember) is { } choice)
        {
            _settings.Update(s => s.CloseWindow = choice);
            _logger.LogInformation("The window's X now {Choice}.", choice == CloseWindowAction.Quit ? "quits Stream Studio" : "keeps Stream Studio running in the tray");
        }

        switch (answer)
        {
            case CloseButtonAnswer.Quit:
                await QuitAsync(endStream: step == CloseButtonStep.AskLive);
                break;
            case CloseButtonAnswer.KeepInTray:
                HideToTray();
                break;
        }
    }

    private void HideToTray()
    {
        Hide();
        if (!_settings.Current.CloseToTrayHintShown)
        {
            _settings.Update(s => s.CloseToTrayHintShown = true);
            _services.GetService<TrayIconService>()?.ShowBalloon("Stream Studio is still running", "Right-click the tray icon to quit.");
        }
    }

    private void BeginQuit() => _ = QuitWithGuardAsync();

    /// <summary>The tray's Quit: while live it asks first, like it always has.</summary>
    private async Task QuitWithGuardAsync()
    {
        if (_quitting) return;
        var live = _relay.Status.Phase == RelayPhase.Live;
        if (live)
        {
            var result = MessageBox.Show(TrayIconService.LivePlatformTextForQuit(_relay.Status), "End stream and quit?", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (result != MessageBoxResult.OK) return;
        }

        await QuitAsync(endStream: live);
    }

    private Task QuitAsync(bool endStream)
    {
        var recording = _services.GetService<IOfflineRecording>()?.Status.Phase;
        if (recording is StreamRecordingPhase.Starting or StreamRecordingPhase.Recording or StreamRecordingPhase.Finishing)
        {
            var answer = MessageBox.Show("Your recording will stop and be saved when Stream Studio closes.", "Stop recording and quit?", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK) return Task.CompletedTask;
        }
        return ((App)Application.Current).ShutdownGracefullyAsync(QuitReason.User, endStream ? StopStreamBeforeQuitAsync : null);
    }

    private async Task StopStreamBeforeQuitAsync()
    {
        if ((_settings.Current.UsesBuiltInEngine() || _settings.Current.Obs.ControlStreaming) && _obs?.Status.State == StreamStudio.Core.Obs.ObsConnectionState.Connected && _obs.Status.Streaming)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _obs.StopStreamingAsync(cts.Token);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not stop the stream before quit"); }
        }
    }

    /// <summary>Quitting: the window goes straight away, while Stream Studio closes everything it started.</summary>
    internal void PrepareForQuit()
    {
        _quitting = true;
        try { PersistPlacement(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Couldn't save the window's position"); }
        Hide();
    }

    /// <summary>Closes the window's browser (WebView2), so its helper programs end now rather than after Stream Studio.</summary>
    internal async Task ReleaseWebViewAsync()
    {
        _previewBridge?.Dispose();
        _previewBridge = null;
        var webView = BlazorView.WebView;

        // BlazorWebView stops sending messages to the page as soon as its disposal starts, so page parts that tidy up
        // through JavaScript never finish (and neither does DisposeAsync, which would close the browser last). Their
        // other clean-up has already run by the time DisposeAsync returns, so after a short wait the browser is closed here.
        Task pageCleanup;
        try
        {
            pageCleanup = BlazorView.DisposeAsync().AsTask();
        }
        catch (Exception ex)
        {
            pageCleanup = Task.FromException(ex);
        }

        if (await Task.WhenAny(pageCleanup, Task.Delay(PageCleanupWait)) == pageCleanup)
        {
            if (pageCleanup.IsFaulted)
                _logger.LogDebug(pageCleanup.Exception, "The page didn't close cleanly while quitting");
        }
        else
        {
            _ = pageCleanup.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        try { webView?.Dispose(); }
        catch (Exception ex) { _logger.LogDebug(ex, "The window's browser didn't close cleanly while quitting"); }
    }

    private void OnWebViewInitializing(object? sender, BlazorWebViewInitializingEventArgs e)
    {
        var args = WebViewBrowserArguments.Build(
            SingleInstanceSignals.IsTestCopy,
            Environment.GetEnvironmentVariable(DevToolsPortVariable));
        e.UserDataFolder = _paths.WebViewDataDir;
        e.EnvironmentOptions = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = args };
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        var core = e.WebView.CoreWebView2;
        core.Settings.IsWebMessageEnabled = true;
        core.SetVirtualHostNameToFolderMapping(MediaUrls.PreviewHost, _paths.MediaDir, CoreWebView2HostResourceAccessKind.Allow);
#if !DEBUG
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += OnWebResourceRequested;
        _controlNewWindowHandlerRemoved = null;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        e.WebView.WebMessageReceived += OnWebMessageReceived;
        core.ContextMenuRequested += OnContextMenuRequested;
        if (_services.GetService<IEnginePreview>() is { } preview)
        {
            _previewBridge = new WebViewPreviewBridge(preview, _logger);
            _previewBridge.Attach(core);
        }

        ApplyTheme(_currentTheme);
    }

    // The control's default hands any address outside the app to Windows, whatever the scheme. Cancel that, so
    // a navigation only leaves the window through OnNavigationStarting, which checks the address first. This covers
    // navigations only: a request for a new window never comes here (see OnWebResourceRequested and OnNewWindowRequested).
    private static void OnUrlLoading(object? sender, UrlLoadingEventArgs e)
    {
        if (e.UrlLoadingStrategy == UrlLoadingStrategy.OpenExternally) e.UrlLoadingStrategy = UrlLoadingStrategy.CancelLoad;
    }

    // The control opens every new window a page asks for with Windows, whatever the address: it never asks UrlLoading, and
    // WebView2 runs all the handlers of NewWindowRequested whatever one of them says. A page's script can't be trusted
    // to stop it either (forms, frames and other windows are out of its reach), so the browser has to refuse the window
    // first. The app's page is served with a sandbox that leaves out allow-popups, which stops form targets, links and
    // window.open in the page and in every frame inside it, as a frame keeps the sandbox of the page that holds it.
    // The control answers a request after this handler is called, so the header goes on once its answer is there.
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.ResourceContext != CoreWebView2WebResourceContext.Document || HostOf(e.Request.Uri) != AppHost) return;
        if (e.Response is not null)
        {
            AddPageSandbox(e);
            return;
        }

        if (Dispatcher.HasShutdownStarted) return;
        var deferral = e.GetDeferral();
        _ = Dispatcher.InvokeAsync(() =>
        {
            try { AddPageSandbox(e); }
            finally { deferral.Complete(); }
        });
    }

    private void AddPageSandbox(CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (e.Response is not { } response)
            {
                _logger.LogError("The app's page was left without its sandbox, so it can ask for new windows: there was no answer to put it on");
                return;
            }

            if (response.Headers.Any(header => header.Key.Equals(PageSandbox.HeaderName, StringComparison.OrdinalIgnoreCase) && PageSandbox.BlocksNewWindows(header.Value))) return;
            response.Headers.AppendHeader(PageSandbox.HeaderName, PageSandbox.HeaderValue);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The app's page was left without its sandbox, so it can ask for new windows");
        }
    }

    // An address leaves the window for the user's browser or mail program only here or in OnNewWindowRequested, and the
    // link policy checks it first in both. The script guard turns a page's own new-window links into navigations that
    // come through here. The control's own new-window handler is taken off at the first navigation, because it is
    // subscribed just after BlazorWebViewInitialized and the control doesn't navigate before that is done.
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_controlNewWindowHandlerRemoved is null)
        {
            var core = BlazorView.WebView?.CoreWebView2;
            _controlNewWindowHandlerRemoved = core is not null && WebViewNewWindowTakeover.TryRemoveControlHandler(BlazorView, core, _logger);
        }

        if (ShouldOpenExternally(e.Uri))
        {
            e.Cancel = true;
            _services.GetRequiredService<IShellService>().OpenExternal(e.Uri);
        }
    }

    // With the control's handler off this is the only one, so the link policy decides. The sandbox stops almost every
    // request for a new window before it gets here: what does is a link inside a frame opened with Ctrl, Shift or the
    // middle button, which the sandbox lets through. Handled keeps WebView2 from opening a window of its own. If the
    // control's handler is still on, it has already given the address to Windows, and nothing here can undo that.
    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (_controlNewWindowHandlerRemoved != true)
        {
            _logger.LogWarning(PageSandbox.NewWindowOpened, SchemeOf(e.Uri));
            return;
        }

        _logger.LogInformation(PageSandbox.NewWindowAsked, SchemeOf(e.Uri));
        _services.GetRequiredService<IShellService>().OpenExternal(e.Uri);
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (!e.ContextMenuTarget.IsEditable) e.Handled = true;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try { message = e.TryGetWebMessageAsString(); }
        catch
        {
            try { message = JsonSerializer.Deserialize<string>(e.WebMessageAsJson); }
            catch { return; }
        }
        if (message is not null && _previewBridge?.TryHandle(message) == true) return;
        if (message is null || !message.StartsWith("ss-drop:", StringComparison.Ordinal)) return;
        var zone = message[8..];
        var paths = new List<string>();
        foreach (var obj in e.AdditionalObjects)
        {
            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path)) paths.Add(file.Path);
        }
        _logger.LogInformation("Files dropped into {Zone}: {Count}", zone, paths.Count);
        _dropService.Raise(zone, paths);
    }

    private static string SchemeOf(string? uriText) => Uri.TryCreate(uriText, UriKind.Absolute, out var uri) ? uri.Scheme : "unknown";

    private static string HostOf(string? uriText) => Uri.TryCreate(uriText, UriKind.Absolute, out var uri) ? uri.Host : "unknown";

    private static bool ShouldOpenExternally(string? uriText)
    {
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "mailto") return true;
        if (uri.Scheme is not ("http" or "https")) return false;
        return uri.Host is not (AppHost or "localhost" or MediaUrls.PreviewHost);
    }

    private static bool ResolveDark(ThemePreference preference)
    {
        if (preference == ThemePreference.Dark) return true;
        if (preference == ThemePreference.Light) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize");
            return (key?.GetValue("AppsUseLightTheme") as int? ?? 1) == 0;
        }
        catch { return true; }
    }

    private static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
