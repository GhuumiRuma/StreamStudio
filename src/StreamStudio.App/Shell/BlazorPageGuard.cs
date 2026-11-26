using System.Windows.Threading;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;

namespace StreamStudio.App.Shell;

/// <summary>
/// What every window that shows the app's pages (the main window and the Magic Mirror) does to keep a page inside it: the
/// page is sent a sandbox that leaves out new windows, an address leaves only through the link policy, and the control's own
/// new-window handler is taken off. One place, so a window can't be added without it.
/// </summary>
internal sealed class BlazorPageGuard
{
    /// <summary>Where BlazorWebView serves the app from: it isn't a real server, the control answers every request in this origin itself.</summary>
    internal const string AppHost = "0.0.0.1";

    private readonly BlazorWebView _view;
    private readonly IServiceProvider _services;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly ScriptProblemLog _scriptProblems;
    private bool? _controlNewWindowHandlerRemoved;

    public BlazorPageGuard(BlazorWebView view, IServiceProvider services, Dispatcher dispatcher, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(logger);
        _view = view;
        _services = services;
        _dispatcher = dispatcher;
        _logger = logger;
        _scriptProblems = new ScriptProblemLog(logger);
        view.UrlLoading += OnUrlLoading;
    }

    /// <summary>Puts the guard on the browser, once the control has made it.</summary>
    public void Attach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += OnWebResourceRequested;
        _controlNewWindowHandlerRemoved = null;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.WebMessageReceived += OnScriptProblemMessage;
        core.ProcessFailed += OnProcessFailed;
    }

    internal const string ScriptProblemPrefix = "ss-script-problem:";

    // The page's error bridge (js/error-bridge.js) reports what went wrong in its scripts, to be written to the log.
    private void OnScriptProblemMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try { message = e.TryGetWebMessageAsString(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
        if (message is not null && message.StartsWith(ScriptProblemPrefix, StringComparison.Ordinal))
        {
            _scriptProblems.TryLog(message[ScriptProblemPrefix.Length..]);
        }
    }

    // The page's browser process stopped. A page that only lost its renderer is reloaded; one whose browser process ended
    // can't be, so it is only recorded. Either way a problem report is kept on this PC.
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind.ToString();
        AppEvents.PageProcessFailed(_logger, kind);
        _services.GetService<ICrashReportWriter>()?.Write("page", new PageProcessFailedException($"The page's {kind} process stopped ({e.Reason}, exit code {e.ExitCode})."));
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            && !_dispatcher.HasShutdownStarted)
        {
            _ = _dispatcher.InvokeAsync(() =>
            {
                try { _view.WebView?.CoreWebView2?.Reload(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
                {
                    _logger.LogWarning(ex, "The page couldn't be reloaded after its process stopped");
                }
            });
        }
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

        if (_dispatcher.HasShutdownStarted) return;
        var deferral = e.GetDeferral();
        _ = _dispatcher.InvokeAsync(() =>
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
            var core = _view.WebView?.CoreWebView2;
            _controlNewWindowHandlerRemoved = core is not null && WebViewNewWindowTakeover.TryRemoveControlHandler(_view, core, _logger);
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

    private static void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (!e.ContextMenuTarget.IsEditable) e.Handled = true;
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
}

/// <summary>Only used to put a stopped page process in a problem report.</summary>
internal sealed class PageProcessFailedException(string message) : Exception(message);
