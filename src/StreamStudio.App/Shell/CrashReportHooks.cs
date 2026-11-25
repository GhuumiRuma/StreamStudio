using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;

namespace StreamStudio.App.Shell;

/// <summary>
/// Where problems nobody caught end up: the window's, the background tasks' and the whole app's unhandled exceptions
/// are logged and written as local problem reports. Also tells the reports what the PC and the settings look like.
/// </summary>
internal sealed class CrashReportHooks(
    CrashReportWriter crashes,
    SessionMarker marker,
    Dispatcher dispatcher,
    Func<Window?> mainWindow,
    Func<bool> dialogsOff)
{
    private DateTimeOffset _lastUiExceptionDialog = DateTimeOffset.MinValue;

    /// <summary>Set once the app's services exist; until then problems are only written as reports.</summary>
    public ILogger? Logger { get; set; }

    /// <summary>Listens for the background and fatal problems. The window's own come in through <see cref="OnDispatcherUnhandledException"/>.</summary>
    public void Install()
    {
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    public void Attach(IServiceProvider services)
    {
        try
        {
            var settings = services.GetRequiredService<ISettingsService>();
            crashes.Attach(
                services.GetRequiredService<ISecretMasker>(),
                services.GetRequiredService<ILogHistory>(),
                () => new CrashReportOptions(settings.Current.Problems.KeepReports, settings.Current.Problems.KeepDaysOrDefault));
            services.GetService<PreviousRunNotice>()?.Set(marker.PreviousRunEndedUnexpectedly);
            if (Logger is not null)
            {
                AppEvents.AppStarted(Logger, System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown");
                if (marker.PreviousRunEndedUnexpectedly) AppEvents.PreviousRunEndedUnexpectedly(Logger);
            }
            var retention = services.GetService<ILogRetention>();
            retention?.Apply(settings.Current.Problems.KeepDaysOrDefault);
            if (retention is not null) retention.Detailed = settings.Current.Problems.DetailedLog;
            var lastDays = settings.Current.Problems.KeepDaysOrDefault;
            settings.Changed += (_, _) =>
            {
                if (retention is not null) retention.Detailed = settings.Current.Problems.DetailedLog;
                var days = settings.Current.Problems.KeepDaysOrDefault;
                if (days == lastDays) return;
                lastDays = days;
                retention?.Apply(days);
                crashes.Prune();
            };
            crashes.SetContext("Video engine", settings.Current.UsesBuiltInEngine() ? "built in" : "own OBS");
            var writer = crashes;
            _ = Task.Run(() => { var cards = GraphicsCards.Read(); if (cards.Count > 0) writer.SetContext("Graphics", string.Join("; ", cards)); });
            try { crashes.SetContext("WebView2", Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (Exception ex) { Logger?.LogDebug(ex, "Could not read the WebView2 version"); }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Problem reports will have fewer details this run");
        }
    }

    public void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (IsPageTeardownError(e.Exception))
        {
            // Components disposed after a page reload can't reach their old JS objects. Nothing is broken.
            Logger?.LogDebug(e.Exception, "Ignored a JS clean-up error after the page reloaded");
            return;
        }
        crashes.Write("window", e.Exception);

        Logger?.LogError(e.Exception, "Unhandled UI exception");

        // A test copy only logs it: a message box plays a Windows sound, which could be heard on a live stream.
        if (dialogsOff() || SingleInstanceSignals.IsTestCopy)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - _lastUiExceptionDialog >= TimeSpan.FromSeconds(30))
        {
            _lastUiExceptionDialog = now;
            // Show it after this handler returns and owned by the main window, so the WebView isn't blocked mid-dispatch.
            dispatcher.BeginInvoke(() =>
            {
                const string message = "Something went wrong, but Stream Studio can keep running. Try that action again.";
                if (mainWindow() is { IsVisible: true } owner)
                {
                    MessageBox.Show(owner, message, "Stream Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(message, "Stream Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }
    }

    internal static bool IsPageTeardownError(Exception exception)
    {
        switch (exception)
        {
            case System.Reflection.TargetInvocationException { InnerException: { } inner }:
                return IsPageTeardownError(inner);
            case AggregateException aggregate:
                var inners = aggregate.Flatten().InnerExceptions;
                return inners.Count > 0 && inners.All(IsPageTeardownError);
            case Microsoft.JSInterop.JSDisconnectedException:
                return true;
            case Microsoft.JSInterop.JSException js:
                return js.Message.Contains("does not exist (has it been disposed?)", StringComparison.Ordinal);
            default:
                return false;
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logger?.LogError(e.Exception, "Unhandled background exception");
        crashes.Write("background task", e.Exception);
        e.SetObserved();
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // The report first: a failing log provider can throw out of the log call and the report would never be written.
        crashes.Write(CrashReportWriter.FatalSource, e.ExceptionObject as Exception);
        Logger?.LogCritical(e.ExceptionObject as Exception, "Fatal app exception");
    }
}
