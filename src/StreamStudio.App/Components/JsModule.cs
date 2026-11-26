using Microsoft.JSInterop;

namespace StreamStudio.App.Components;

/// <summary>
/// One of the page's scripts (under wwwroot/js) that a component uses: imported the first time it's needed and let go
/// of when the component goes. By then the page may have gone (the window closed or reloaded), so letting go never throws.
/// </summary>
public sealed class JsModule(IJSRuntime js, string path)
{
    private IJSObjectReference? _module;

    public bool IsLoaded => _module is not null;

    /// <summary>The script, imported the first time.</summary>
    public async ValueTask<IJSObjectReference> GetAsync() => _module ??= await js.InvokeAsync<IJSObjectReference>("import", path);

    public async ValueTask InvokeVoidAsync(string identifier, params object?[]? args) => await (await GetAsync()).InvokeVoidAsync(identifier, args);

    public async ValueTask<T> InvokeAsync<T>(string identifier, params object?[]? args) => await (await GetAsync()).InvokeAsync<T>(identifier, args);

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
