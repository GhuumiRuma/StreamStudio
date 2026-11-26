using Microsoft.JSInterop;
using StreamStudio.App.Components;

namespace StreamStudio.IntegrationTests.Components;

/// <summary>
/// How a component's script (the app's <c>JsModule</c>, compiled in here) is let go of while the page is still busy with
/// it: a call that hasn't gone yet never reaches the page afterwards, letting go never waits for the page, and the last
/// call goes after the ones before it. Also which failures the Try calls pass over. The page is a fake that answers when
/// the test says. These need nothing else, so they always run.
/// </summary>
public sealed class JsModuleTests
{
    [Fact]
    public async Task A_call_waiting_for_the_import_never_reaches_the_page_once_the_script_is_let_go()
    {
        var page = new FakePage { ImportWaits = true };
        var script = new JsModule(page, "./js/test.js");

        var attach = script.InvokeVoidAsync("attach", "button").AsTask();
        var release = script.ReleaseAsync("detach", "button");

        Assert.True(release.IsCompletedSuccessfully, "Letting go doesn't wait for the import.");
        Assert.Null(await release);
        page.FinishImport();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attach);
        await page.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["import", "dispose"], page.Asked);
        Assert.False(script.IsLoaded);
    }

    [Fact]
    public async Task Letting_go_while_a_call_is_on_its_way_sends_the_last_call_after_it_at_once()
    {
        var page = new FakePage();
        page.Unanswered.Add("attach");
        var script = new JsModule(page, "./js/test.js");

        var attach = script.InvokeAsync<int>("attach", "root").AsTask();
        var release = script.ReleaseAsync("detach", "root");

        Assert.True(release.IsCompletedSuccessfully, "Letting go doesn't wait for the answer to the call before.");
        Assert.Null(await release);
        Assert.Null(await script.ReleaseAsync("detach", "root"));
        Assert.False(attach.IsCompleted);
        Assert.Equal(["import", "attach", "detach", "dispose"], page.Asked);
    }

    [Fact]
    public async Task When_no_call_reached_the_page_no_last_call_is_sent_and_later_calls_end_canceled()
    {
        var page = new FakePage { ImportWaits = true };
        var script = new JsModule(page, "./js/test.js");
        var dispatcher = new QueuedContext();
        var attach = dispatcher.Run(() => script.InvokeVoidAsync("attach", "list").AsTask());

        // The import is in, but the call waiting for it is still queued on the dispatcher when the component goes.
        page.FinishImport();
        Assert.Null(await script.ReleaseAsync("detach", "list"));
        dispatcher.RunQueued();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attach);
        Assert.False(script.IsLoaded);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => script.InvokeVoidAsync("scrollToNewest", "list").AsTask());
        Assert.Equal(["import", "dispose"], page.Asked);
    }

    [Fact]
    public async Task A_failed_import_is_tried_again_by_the_next_call()
    {
        var page = new FakePage { FirstImportFails = true };
        var script = new JsModule(page, "./js/test.js");

        await Assert.ThrowsAsync<JSException>(() => script.InvokeVoidAsync("attach", "list").AsTask());
        Assert.False(script.IsLoaded);
        await script.InvokeVoidAsync("attach", "list");

        Assert.True(script.IsLoaded);
        Assert.Equal(["import", "import", "attach"], page.Asked);
    }

    [Fact]
    public async Task Try_calls_go_through_while_the_page_is_there()
    {
        var page = new FakePage();
        var script = new JsModule(page, "./js/test.js");

        Assert.True(await script.TryInvokeVoidAsync("attach", "list"));
        Assert.True(await JsModule.TryAsync(async () => await script.InvokeAsync<bool>("open", "menu")));

        Assert.Equal(["import", "attach", "open"], page.Asked);
    }

    [Fact]
    public async Task Try_calls_say_no_when_the_page_went_or_the_call_failed_with_it_and_pass_on_only_the_failure()
    {
        var page = new FakePage();
        var script = new JsModule(page, "./js/test.js");
        var failed = new List<JSException>();

        page.CallsFail = new JSDisconnectedException("The page went.");
        Assert.False(await script.TryInvokeVoidAsync("attach", "list"));
        Assert.False(await JsModule.TryAsync(() => script.InvokeVoidAsync("focus", "list"), failed.Add));
        Assert.Empty(failed);

        page.CallsFail = new JSException("The page reloaded.");
        Assert.False(await script.TryInvokeVoidAsync("attach", "list"));
        Assert.False(await JsModule.TryAsync(() => script.InvokeVoidAsync("focus", "list"), failed.Add));
        Assert.Equal("The page reloaded.", Assert.Single(failed).Message);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await JsModule.TryAsync(() => throw new InvalidOperationException("A bug.")));
    }

    [Fact]
    public async Task A_try_call_after_the_script_is_let_go_still_ends_canceled()
    {
        var page = new FakePage();
        var script = new JsModule(page, "./js/test.js");
        Assert.True(await script.TryInvokeVoidAsync("attach", "list"));

        Assert.Null(await script.ReleaseAsync("detach", "list"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => script.TryInvokeVoidAsync("scrollToNewest", "list").AsTask());
        Assert.Equal(["import", "attach", "detach", "dispose"], page.Asked);
    }

    /// <summary>
    /// The page. It notes what it's asked, in order (the import, each call by name, and "dispose" when the script is let
    /// go of), and answers at once unless the test holds the answer back.
    /// </summary>
    private sealed class FakePage : IJSRuntime
    {
        private readonly List<string> _asked = [];
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action? _finishImport;

        public IReadOnlyList<string> Asked => _asked;

        /// <summary>
        /// Done once the script is disposed. Disposing it when the import comes in may run after the call that waited
        /// for it, on another thread, so a test waits for this before reading <see cref="Asked"/>.
        /// </summary>
        public Task Disposed => _disposed.Task;

        /// <summary>The import is answered only by <see cref="FinishImport"/>.</summary>
        public bool ImportWaits { get; init; }

        /// <summary>The first import fails, like a script that couldn't load.</summary>
        public bool FirstImportFails { get; init; }

        /// <summary>Calls the page is still running, so it never answers them.</summary>
        public HashSet<string> Unanswered { get; } = [];

        /// <summary>Calls to the script fail with this, like a page that has gone or reloaded.</summary>
        public Exception? CallsFail { get; set; }

        public void FinishImport() => _finishImport!();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("import", identifier);
            var first = !_asked.Contains(identifier);
            _asked.Add(identifier);
            if (FirstImportFails && first) return ValueTask.FromException<TValue>(new JSException("The script couldn't load."));
            var script = (TValue)(object)new FakeScript(this);
            if (!ImportWaits) return ValueTask.FromResult(script);
            var answer = new TaskCompletionSource<TValue>();
            _finishImport = () => answer.SetResult(script);
            return new ValueTask<TValue>(answer.Task);
        }

        private sealed class FakeScript(FakePage page) : IJSObjectReference
        {
            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            {
                if (page.CallsFail is { } fails) return ValueTask.FromException<TValue>(fails);
                page._asked.Add(identifier);
                return page.Unanswered.Contains(identifier) ? new ValueTask<TValue>(new TaskCompletionSource<TValue>().Task) : ValueTask.FromResult(default(TValue)!);
            }

            public ValueTask DisposeAsync()
            {
                page._asked.Add("dispose");
                page._disposed.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Like the app's dispatcher: what's posted to it waits until the test runs it.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queued = new();

        public override void Post(SendOrPostCallback d, object? state) => _queued.Enqueue((d, state));

        /// <summary>Runs <paramref name="start"/> here, so what it awaits comes back here.</summary>
        public T Run<T>(Func<T> start)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return start();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void RunQueued()
        {
            while (_queued.TryDequeue(out var work)) work.Callback(work.State);
        }
    }
}
