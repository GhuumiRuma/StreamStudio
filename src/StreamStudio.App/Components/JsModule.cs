using Microsoft.JSInterop;

namespace StreamStudio.App.Components;

/// <summary>
/// One of the page's scripts (under wwwroot/js) that a component uses: imported the first time it's needed and let go
/// of when the component goes. By then the page may have gone (the window closed or reloaded), so letting go never throws.
/// Once it's let go of, no call reaches the page: one still waiting for the import, or made later, ends canceled (which
/// Blazor ignores), so the page is never handed something the component has let go of. The Try calls, for a call made
/// while the component is on the page, don't throw when the page has gone or the call failed with it either.
/// </summary>
public sealed class JsModule(IJSRuntime js, string path)
{
    private Task<IJSObjectReference>? _import;
    private bool _called;
    private bool _released;

    /// <summary>Imported, and not let go of.</summary>
    public bool IsLoaded => !_released && _import is { IsCompletedSuccessfully: true };

    /// <summary>The script, imported the first time.</summary>
    public async ValueTask<IJSObjectReference> GetAsync() => Calling(await ImportAsync());

    public async ValueTask InvokeVoidAsync(string identifier, params object?[]? args) => await Calling(await ImportAsync()).InvokeVoidAsync(identifier, args);

    public async ValueTask<T> InvokeAsync<T>(string identifier, params object?[]? args) => await Calling(await ImportAsync()).InvokeAsync<T>(identifier, args);

    /// <summary>
    /// Calls <paramref name="identifier"/> while the component is on the page. False when the page went meanwhile, or
    /// was reloaded and the call failed with it. Once the script is let go of, the call still ends canceled.
    /// </summary>
    public ValueTask<bool> TryInvokeVoidAsync(string identifier, params object?[]? args) => TryAsync(() => InvokeVoidAsync(identifier, args));

    /// <summary>
    /// Runs a call into the page the way the Try calls run theirs (moving focus, say, or a script call whose answer
    /// matters): false when the page went meanwhile, or was reloaded and the call failed with it. <paramref name="failed"/>
    /// hears about a call that failed, for a caller that logs it or undoes what it expected. Anything else still throws,
    /// including a call canceled because the script was let go of.
    /// </summary>
    public static async ValueTask<bool> TryAsync(Func<ValueTask> call, Action<JSException>? failed = null)
    {
        try
        {
            await call();
            return true;
        }
        catch (JSDisconnectedException)
        {
            return false;
        }
        catch (JSException ex)
        {
            failed?.Invoke(ex);
            return false;
        }
    }

    /// <summary>
    /// Calls <paramref name="identifier"/> one last time when given (a "detach"), then lets the script go. That call goes
    /// only when an earlier one reached the page, and at once: the page runs it after those, so it never waits for their
    /// answers (a page that has gone never sends them). Returns what went wrong because the page had gone, for a caller
    /// that logs it.
    /// </summary>
    public async ValueTask<Exception?> ReleaseAsync(string? identifier = null, params object?[]? args)
    {
        if (_released) return null;
        _released = true;
        if (_import is { IsCompleted: false } importing)
        {
            // Nothing has reached the page yet, so there's nothing to undo: the script goes once it's here.
            _ = DisposeOnceImportedAsync(importing);
            return null;
        }

        if (_import is not { IsCompletedSuccessfully: true } imported) return null;
        var module = imported.Result;
        try
        {
            if (identifier is not null && _called) await module.InvokeVoidAsync(identifier, args);
            await module.DisposeAsync();
            return null;
        }
        catch (Exception ex) when (IsPageGone(ex))
        {
            return ex;
        }
    }

    /// <summary>The import, started the first time. One that failed is tried again.</summary>
    private Task<IJSObjectReference> ImportAsync()
    {
        ThrowIfReleased();
        if (_import is { IsFaulted: true } or { IsCanceled: true }) _import = null;
        return _import ??= js.InvokeAsync<IJSObjectReference>("import", path).AsTask();
    }

    /// <summary>
    /// The script, for a call sent right after it with no await in between, so letting go can't slip in first. From then
    /// on, letting go sends its last call.
    /// </summary>
    private IJSObjectReference Calling(IJSObjectReference module)
    {
        ThrowIfReleased();
        _called = true;
        return module;
    }

    private void ThrowIfReleased()
    {
        if (_released) throw new OperationCanceledException("The script was let go of.");
    }

    private static async Task DisposeOnceImportedAsync(Task<IJSObjectReference> importing)
    {
        try
        {
            await (await importing).DisposeAsync();
        }
        catch (Exception ex) when (IsPageGone(ex))
        {
        }
    }

    private static bool IsPageGone(Exception ex) => ex is JSDisconnectedException or JSException or OperationCanceledException or InvalidOperationException;
}
