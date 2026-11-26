using Microsoft.JSInterop;

namespace StreamStudio.App.Components;

/// <summary>
/// One of the page's scripts (under wwwroot/js) that a component uses: imported the first time it's needed and let go
/// of when the component goes. The page can go (the window closed or reloaded) at any moment, so the Try calls and
/// letting go never throw because of that.
/// </summary>
public sealed class JsModule(IJSRuntime js, string path)
{
    private IJSObjectReference? _module;

    public bool IsLoaded => _module is not null;

    /// <summary>The script, imported the first time.</summary>
    public async ValueTask<IJSObjectReference> GetAsync() => _module ??= await js.InvokeAsync<IJSObjectReference>("import", path);

    public async ValueTask InvokeVoidAsync(string identifier, params object?[]? args) => await (await GetAsync()).InvokeVoidAsync(identifier, args);

    public async ValueTask<T> InvokeAsync<T>(string identifier, params object?[]? args) => await (await GetAsync()).InvokeAsync<T>(identifier, args);

    /// <summary>Imports the script now, if it isn't yet. False when the page went meanwhile.</summary>
    public ValueTask<bool> TryLoadAsync() => TryAsync(async () => await GetAsync());

    /// <summary>
    /// Calls <paramref name="identifier"/> while the component is on the page. False when the page went meanwhile, or
    /// was reloaded and the call failed with it.
    /// </summary>
    public ValueTask<bool> TryInvokeVoidAsync(string identifier, params object?[]? args) => TryAsync(() => InvokeVoidAsync(identifier, args));

    /// <summary>
    /// Runs a call into the page the way the Try calls run theirs (moving focus, say, or a script call whose answer
    /// matters): false when the page went meanwhile, or was reloaded and the call failed with it. <paramref name="failed"/>
    /// hears about a call that failed, for a caller that logs it or undoes what it expected.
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
    /// Calls <paramref name="identifier"/> one last time when given (a "detach"), then lets the script go. Nothing happens
    /// when it was never imported. Returns what went wrong because the page had gone, for a caller that logs it.
    /// </summary>
    public async ValueTask<Exception?> ReleaseAsync(string? identifier = null, params object?[]? args)
    {
        var module = _module;
        _module = null;
        if (module is null) return null;
        try
        {
            if (identifier is not null) await module.InvokeVoidAsync(identifier, args);
            await module.DisposeAsync();
            return null;
        }
        catch (Exception ex) when (ex is JSDisconnectedException or JSException or OperationCanceledException or InvalidOperationException)
        {
            return ex;
        }
    }
}
