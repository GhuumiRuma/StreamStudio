using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;
using StreamStudio.App.Components;

namespace StreamStudio.IntegrationTests.Components;

/// <summary>
/// The calls components make into a page script while they're on the page: the page going (the window closed), or a
/// call failing with it (the page reloaded), comes back as false instead of throwing, and anything else still throws.
/// These need nothing else, so they always run.
/// </summary>
public sealed class JsModuleTests
{
    [Fact]
    public async Task TryCallsGoThroughWhileThePageIsThere()
    {
        var page = new FakePage();
        var module = new JsModule(page, "./js/menu.js");
        var open = false;

        Assert.True(await module.TryLoadAsync());
        Assert.True(await module.TryInvokeVoidAsync("attach", 1));
        Assert.True(await JsModule.TryAsync(async () => open = await module.InvokeAsync<bool>("open", 2)));
        Assert.True(open);
        Assert.Equal(["import ./js/menu.js", "attach 1", "open 2"], page.Calls);
    }

    [Fact]
    public async Task TryCallsSayNoInsteadOfThrowingWhenThePageWentOrTheCallFailedWithIt()
    {
        var page = new FakePage();
        var module = new JsModule(page, "./js/menu.js");

        page.Fails = new JSDisconnectedException("The page went.");
        Assert.False(await module.TryLoadAsync());
        Assert.False(await module.TryInvokeVoidAsync("attach"));

        page.Fails = new JSException("The page reloaded.");
        Assert.False(await module.TryLoadAsync());
        Assert.False(await module.TryInvokeVoidAsync("attach"));
    }

    [Fact]
    public async Task OnlyACallThatFailedIsPassedOnAndAnythingElseStillThrows()
    {
        var failed = new List<JSException>();

        Assert.False(await JsModule.TryAsync(() => throw new JSDisconnectedException("The page went."), failed.Add));
        Assert.Empty(failed);
        Assert.False(await JsModule.TryAsync(() => throw new JSException("The page reloaded."), failed.Add));
        Assert.Equal("The page reloaded.", Assert.Single(failed).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await JsModule.TryAsync(() => throw new InvalidOperationException("A bug.")));
    }

    /// <summary>A page whose script answers true to everything, or throws <see cref="Fails"/> when it's set.</summary>
    private sealed class FakePage : IJSRuntime, IJSObjectReference
    {
        private const DynamicallyAccessedMemberTypes JsonSerialized =
            DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties;

        public List<string> Calls { get; } = [];

        public Exception? Fails { get; set; }

        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (Fails is { } fails) throw fails;
            Calls.Add(string.Join(' ', [identifier, .. (args ?? []).Select(a => a?.ToString())]));
            object answer = typeof(TValue) == typeof(IJSObjectReference) ? this : true;
            return ValueTask.FromResult(answer is TValue value ? value : default!);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
