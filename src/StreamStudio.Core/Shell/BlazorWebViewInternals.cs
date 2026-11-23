namespace StreamStudio.Core.Shell;

/// <summary>
/// The names of the private parts of the BlazorWebView package that the app reaches into, to take the control's own
/// new-window handler off the browser. A package update can rename them, so a test checks them against the package the
/// build uses, and the app says so in its log when it can't find them.
/// </summary>
public static class BlazorWebViewInternals
{
    public const string PackageId = "Microsoft.AspNetCore.Components.WebView.Wpf";

    public const string ControlType = "Microsoft.AspNetCore.Components.WebView.Wpf.BlazorWebView";

    /// <summary>The control's private field that holds the part which talks to the browser.</summary>
    public const string ManagerField = "_webviewManager";

    public const string ManagerType = "Microsoft.AspNetCore.Components.WebView.WebView2.WebView2WebViewManager";

    /// <summary>The manager's private handler of the browser's new-window event: it hands any address to Windows.</summary>
    public const string NewWindowHandler = "CoreWebView2_NewWindowRequested";

    /// <summary>Logged once the control's handler is off. The opt-in end-to-end test looks for it.</summary>
    public const string TakeoverDone = "BlazorWebView's own new-window handler is off, so the link policy decides every new window";

    /// <summary>
    /// The start of the lines logged, as errors, when the control's handler could not be taken off. Only the page
    /// sandbox stops new windows then. The opt-in end-to-end test fails if it finds this in the log.
    /// </summary>
    public const string TakeoverFailedStart = "BlazorWebView's own new-window handler is still on";

    public const string TakeoverNotFound = TakeoverFailedStart + ": it no longer looks the way this app expects, so only the page sandbox stops new windows";

    public const string TakeoverFailed = TakeoverFailedStart + ": it could not be taken off, so only the page sandbox stops new windows";
}
