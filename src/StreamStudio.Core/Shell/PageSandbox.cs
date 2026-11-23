namespace StreamStudio.Core.Shell;

/// <summary>
/// The sandbox the app's page is served with. Nothing on the page ever opens a window of its own: an address only
/// leaves the window through the link policy (<see cref="ExternalUrlPolicy"/>), so the sandbox leaves out allow-popups and
/// the browser itself refuses every request for a new window, from the page and from every frame inside it. That has to
/// happen in the browser: BlazorWebView's own new-window handler hands the address to Windows without asking anyone.
/// </summary>
public static class PageSandbox
{
    public const string HeaderName = "Content-Security-Policy";

    /// <summary>
    /// The start of the lines the window logs when a page asks for a new window, which the sandbox should have stopped
    /// before it got that far (only a link opened with Ctrl, Shift or the middle button inside a frame still gets here).
    /// The opt-in end-to-end test counts these lines, and the scheme of the address follows.
    /// </summary>
    public const string NewWindowAskedStart = "A page asked for a new window with a ";

    /// <summary>Logged when the window's link policy decides what happens to the new window.</summary>
    public const string NewWindowAsked = NewWindowAskedStart + "{Scheme} address, which the link policy decides";

    /// <summary>Logged when the control's own handler is still on: it has already given the address to Windows.</summary>
    public const string NewWindowOpened = NewWindowAskedStart + "{Scheme} address, which the control has already given to Windows";

    /// <summary>
    /// What the page needs and nothing more: its scripts, its own origin (the app's storage and its messages to Stream
    /// Studio) and forms (a form that isn't allowed doesn't even raise its submit event, which Enter in a field relies on).
    /// </summary>
    private static readonly string[] Allowed = ["allow-scripts", "allow-same-origin", "allow-forms"];

    public static string HeaderValue { get; } = "sandbox " + string.Join(' ', Allowed);

    /// <summary>
    /// Whether this Content-Security-Policy header value stops its document opening new windows: a policy (they are
    /// separated by commas) whose first sandbox directive doesn't allow popups. A second sandbox directive in the same
    /// policy is ignored, as browsers do.
    /// </summary>
    public static bool BlocksNewWindows(string? policy)
    {
        if (string.IsNullOrWhiteSpace(policy)) return false;
        foreach (var one in policy.Split(','))
        {
            var sandbox = one.Split(';')
                .Select(directive => directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(words => words.Length > 0 && words[0].Equals("sandbox", StringComparison.OrdinalIgnoreCase));
            if (sandbox is not null && !sandbox.Skip(1).Contains("allow-popups", StringComparer.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
