using Microsoft.JSInterop;

namespace StreamStudio.App.Components;

/// <summary>The page's own helper script (<c>js/ui.js</c>): focus, scroll and the undo shortcut.</summary>
public interface IUiInterop
{
    /// <summary>Moves keyboard focus to the first element matching <paramref name="selector"/>.</summary>
    ValueTask FocusAsync(string selector);

    ValueTask ScrollToTopAsync(string selector);

    /// <summary>Scrolls the element into view and focuses the first <paramref name="focusSelector"/> inside it.</summary>
    ValueTask RevealAsync(string selector, string focusSelector);

    /// <summary>Starts sending Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z outside text fields to <paramref name="target"/>.</summary>
    ValueTask RegisterUndoShortcutAsync<T>(DotNetObjectReference<T> target) where T : class;

    ValueTask UnregisterUndoShortcutAsync();
}

internal sealed class UiInterop(IJSRuntime js) : IUiInterop
{
    private const string Module = "./js/ui.js";

    public ValueTask FocusAsync(string selector) => CallAsync("focusElement", selector);

    public ValueTask ScrollToTopAsync(string selector) => CallAsync("scrollToTop", selector);

    public ValueTask RevealAsync(string selector, string focusSelector) => CallAsync("revealElement", selector, focusSelector);

    public ValueTask RegisterUndoShortcutAsync<T>(DotNetObjectReference<T> target) where T : class => CallAsync("registerUndoShortcut", target);

    public ValueTask UnregisterUndoShortcutAsync() => CallAsync("unregisterUndoShortcut");

    // The module keeps its state on the page, so a short-lived handle per call is enough and can't go stale when the page reloads.
    private async ValueTask CallAsync(string function, params object?[] args)
    {
        await using var ui = await js.InvokeAsync<IJSObjectReference>("import", Module);
        await ui.InvokeVoidAsync(function, args);
    }
}
