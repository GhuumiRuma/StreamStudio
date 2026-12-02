using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using StreamStudio.App.Components.Pages;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;

namespace StreamStudio.App.Shell;

/// <summary>
/// Opens and closes the Magic Mirror window. Like ReelForge's editor it is its own window, owned by the main window and opened
/// from the sidebar; unlike it, it shows the app's own makeup pages (<see cref="MagicMirrorRoot"/>) rather than a separate bundle.
/// </summary>
internal sealed class MagicMirrorWindowHost(IServiceProvider services, ILogger<MagicMirrorWindowHost> logger) : IMagicMirrorWindow
{
    private MagicMirrorWindow? _window;

    public void Open() => RunOnUi(() =>
    {
        if (_window is null)
        {
            _window = new MagicMirrorWindow(services, logger) { Owner = Application.Current.MainWindow };
            _window.Closed += (_, _) => _window = null;
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    });

    public void Close() => RunOnUi(() => _window?.Close());

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) action();
        else _ = dispatcher.InvokeAsync(action);
    }
}

/// <summary>The window itself: one browser showing <see cref="MagicMirrorRoot"/>, sharing the app's settings, engine and look library.</summary>
internal sealed class MagicMirrorWindow : Window
{
    private readonly BlazorWebView _view = new() { HostPage = @"wwwroot\index.html" };
    private readonly IServiceProvider _services;
    private readonly AppPaths _paths;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly BlazorPageGuard _guard;
    private readonly WpfAppVisibility? _visibility;

    public MagicMirrorWindow(IServiceProvider services, ILogger logger)
    {
        _services = services;
        _logger = logger;
        _paths = services.GetRequiredService<AppPaths>();
        _settings = services.GetRequiredService<ISettingsService>();
        Title = MagicMirrorWords.WindowTitle;
        Width = 1280;
        Height = 820;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = Application.Current.MainWindow?.Icon;
        Content = _view;

        _view.Services = services;
        _view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(MagicMirrorRoot) });
        _guard = new BlazorPageGuard(_view, services, Dispatcher, logger);
        _view.BlazorWebViewInitializing += OnInitializing;
        _view.BlazorWebViewInitialized += OnInitialized;
        SourceInitialized += (_, _) => ApplyTheme();
        _settings.Changed += OnSettingsChanged;
        _visibility = services.GetService<WpfAppVisibility>();
        IsVisibleChanged += (_, _) => UpdateVisibility();
        StateChanged += (_, _) => UpdateVisibility();
        Closed += OnClosed;
    }

    private void OnInitializing(object? sender, BlazorWebViewInitializingEventArgs e)
    {
        // Same folder and options as the main window: one browser profile can't be opened with two sets of options.
        e.UserDataFolder = _paths.WebViewDataDir;
        e.EnvironmentOptions = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = WebViewBrowserArguments.Build(SingleInstanceSignals.IsTestCopy, Environment.GetEnvironmentVariable(MainWindow.DevToolsPortVariable)),
        };
    }

    private void OnInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        var core = e.WebView.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(MediaUrls.PreviewHost, _paths.MediaDir, CoreWebView2HostResourceAccessKind.Allow);
#if !DEBUG
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
#endif
        _guard.Attach(core);
        ApplyTheme();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(ApplyTheme);
    }

    private void ApplyTheme()
    {
        var dark = MainWindow.ResolveDark(_settings.Current.Theme);
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#111018" : "#F7F4FF"));
        if (PresentationSource.FromVisual(this) is HwndSource source) MainWindow.SetDarkTitleBar(source.Handle, dark);
        if (_view.WebView?.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    // The preview stops while the mirror can't be seen, as it does for the main window.
    private void UpdateVisibility() => _visibility?.Update(VisibilityKey, IsVisible && WindowState != WindowState.Minimized);

    private const string VisibilityKey = "magic-mirror";

    private async void OnClosed(object? sender, EventArgs e)
    {
        try
        {
            _visibility?.Update(VisibilityKey, false);
            _settings.Changed -= OnSettingsChanged;
            // Closing the page lets go of its camera pictures straight away. BlazorWebView stops talking to the page once its
            // disposal starts, so the page's own clean-up can hang: wait a moment, then close the browser regardless.
            Task pageCleanup;
            try { pageCleanup = _view.DisposeAsync().AsTask(); }
            catch (Exception ex) { pageCleanup = Task.FromException(ex); }
            if (await Task.WhenAny(pageCleanup, Task.Delay(TimeSpan.FromMilliseconds(250))) == pageCleanup)
            {
                if (pageCleanup.IsFaulted) _logger.LogDebug(pageCleanup.Exception, "The Magic Mirror's page didn't close cleanly");
            }
            else
            {
                _ = pageCleanup.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            try { _view.WebView?.Dispose(); }
            catch (Exception ex) { _logger.LogDebug(ex, "The Magic Mirror's browser didn't close cleanly"); }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The Magic Mirror didn't close cleanly");
        }
    }
}
