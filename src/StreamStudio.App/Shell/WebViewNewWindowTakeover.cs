using System.Reflection;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>
/// BlazorWebView subscribes its own handler to the browser's new-window event, and that handler hands whatever address
/// is asked for to Windows without asking the link policy. WebView2 runs every subscribed handler whatever another one
/// decides, so a handler of the window's own can't stop it: it has to come off. The handler is a private method of a
/// private part of the control, so it is found by name (<see cref="BlazorWebViewInternals"/>).
/// </summary>
internal static class WebViewNewWindowTakeover
{
    /// <summary>
    /// Takes the control's handler off the browser's new-window event. Call it once the control has finished setting
    /// itself up (it subscribes just after BlazorWebViewInitialized). Returns whether the handler is gone, which makes
    /// the window's own handler the only one.
    /// </summary>
    public static bool TryRemoveControlHandler(BlazorWebView control, CoreWebView2 core, ILogger logger)
    {
        try
        {
            var manager = typeof(BlazorWebView).GetField(BlazorWebViewInternals.ManagerField, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(control);
            var handler = manager?.GetType().GetMethod(
                BlazorWebViewInternals.NewWindowHandler,
                BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(object), typeof(CoreWebView2NewWindowRequestedEventArgs)]);
            if (manager is null || handler is null)
            {
                logger.LogError(BlazorWebViewInternals.TakeoverNotFound);
                return false;
            }

            core.NewWindowRequested -= (EventHandler<CoreWebView2NewWindowRequestedEventArgs>)Delegate.CreateDelegate(
                typeof(EventHandler<CoreWebView2NewWindowRequestedEventArgs>), manager, handler);
            logger.LogInformation(BlazorWebViewInternals.TakeoverDone);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, BlazorWebViewInternals.TakeoverFailed);
            return false;
        }
    }
}
