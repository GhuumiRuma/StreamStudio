using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Presentation.CloudLibrary;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Tests.Platforms;
using static StreamStudio.Core.Tests.Presentation.CloudLibrary.CloudFilesSample;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>
/// What the Cloud files page does when she acts on it (signs in, resyncs, clears) and when it opens and closes: that a request is only
/// taken when it makes sense, that what she was shown is exactly what is sent to the sync, that a failure is said in plain words,
/// and that a page that has gone stays gone.
/// </summary>
public sealed class CloudFilesModelActionTests
{
    // A request that should have been ignored would wait on the run the test is holding, so it must not be allowed to wait forever.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CloudClearPlan OnePlan(params CloudAsset[] assets) =>
        new(assets, assets.Sum(static asset => asset.Bytes), 0, 0, false);

    private static async Task<CloudFilesRig> UnavailableAsync()
    {
        var rig = new CloudFilesRig();
        try
        {
            rig.Lister.Fails(new CloudLibraryException(CloudProblemKind.Unavailable, "The library is down for a bit."));
            rig.Start();
            await rig.ExpectDueAsync(15);
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    private static async Task<CloudFilesRig> RigAsync(string which)
    {
        switch (which)
        {
            case "not set up": return new CloudFilesRig(setUp: false);
            case "loading": return new CloudFilesRig();
            case "signed out": return await CloudFilesRig.SignedOutAsync();
            case "unavailable": return await UnavailableAsync();
            case "ready": return await CloudFilesRig.ReadyAsync(Asset("a"));
            default: throw new ArgumentOutOfRangeException(nameof(which), which, "Not a state the page can be in.");
        }
    }

    private static async Task<CloudFilesRig> AfterResyncAsync(Func<SyncCall, Task<bool>> behaviour)
    {
        var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        try
        {
            rig.Sync.Behaviour = behaviour;
            await rig.Model.ResyncAsync();
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    // Signing in.

    [Theory]
    [InlineData("not set up")]
    [InlineData("loading")]
    [InlineData("unavailable")]
    [InlineData("ready")]
    public async Task Signing_in_is_only_taken_up_while_the_page_is_asking_for_it(string which)
    {
        using var rig = await RigAsync(which);

        await rig.Model.SignInAsync();

        Assert.Equal(0, rig.SignIn.Calls);
        Assert.False(rig.State.SigningIn);
    }

    [Fact]
    public async Task A_second_sign_in_is_ignored_while_the_window_is_open_and_the_window_is_not_cancelled_by_it()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        var window = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.SignIn.Behaviour = _ => window.Task;

        var first = rig.Model.SignInAsync();
        Assert.True(rig.State.SigningIn);
        Assert.Null(rig.State.Notice);
        await rig.Model.SignInAsync().WaitAsync(Patience);

        var token = Assert.Single(rig.SignIn.Tokens);
        Assert.True(token.CanBeCanceled);
        Assert.False(token.IsCancellationRequested);

        window.SetResult();
        await first;

        Assert.False(rig.State.SigningIn);
    }

    [Fact]
    public async Task After_signing_in_the_library_is_looked_at_at_once()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        rig.Lister.Returns(Asset("a"));

        await rig.Model.SignInAsync();
        await rig.ExpectDueAsync(15);

        Assert.Equal(new[] { 0, 0 }, rig.Lister.Times);
        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Equal(new[] { "a" }, rig.Ids);
    }

    [Fact]
    public async Task Closing_the_sign_in_window_says_nothing()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        rig.SignIn.Behaviour = _ => Task.FromCanceled(new CancellationToken(true));

        await rig.Model.SignInAsync();

        Assert.Null(rig.State.Notice);
        Assert.False(rig.State.SigningIn);
    }

    [Fact]
    public async Task A_sign_in_the_library_refuses_says_why_in_the_librarys_own_words()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        rig.SignIn.Behaviour = _ => Task.FromException(new CloudLibraryException(CloudProblemKind.NotAllowed, "That account can't use this library."));

        await rig.Model.SignInAsync();

        Assert.Equal("That account can't use this library.", rig.State.Notice);
        Assert.False(rig.State.SigningIn);
        Assert.Equal(CloudFilesPhase.SignedOut, rig.State.Phase);
    }

    [Fact]
    public async Task A_sign_in_that_fails_for_a_reason_she_should_not_see_says_it_plainly_and_logs_only_its_kind()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        rig.SignIn.Behaviour = _ => Task.FromException(new InvalidOperationException("secret-detail the app should never show"));

        await rig.Model.SignInAsync();

        Assert.Equal(CloudFilesWords.SignInDidNotFinish, rig.State.Notice);
        Assert.True(rig.Log.Has("InvalidOperationException"));
        Assert.False(rig.Log.Has("secret-detail"));
    }

    [Fact]
    public async Task A_new_attempt_clears_what_the_last_one_said()
    {
        using var rig = await CloudFilesRig.SignedOutAsync();
        rig.SignIn.Behaviour = _ => Task.FromException(new CloudLibraryException(CloudProblemKind.NotAllowed, "That account can't use this library."));
        await rig.Model.SignInAsync();
        Assert.NotNull(rig.State.Notice);

        var window = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.SignIn.Behaviour = _ => window.Task;
        var again = rig.Model.SignInAsync();

        Assert.Null(rig.State.Notice);
        Assert.True(rig.State.SigningIn);

        window.SetResult();
        await again;
    }

    [Fact]
    public async Task Closing_the_page_closes_an_open_sign_in_window()
    {
        var rig = await CloudFilesRig.SignedOutAsync();
        rig.SignIn.Behaviour = token => new TaskCompletionSource().Task.WaitAsync(token);
        var signingIn = rig.Model.SignInAsync();
        var token = Assert.Single(rig.SignIn.Tokens);
        Assert.False(token.IsCancellationRequested);

        rig.Dispose();

        Assert.True(token.IsCancellationRequested);
        await signingIn.WaitAsync(Patience);
    }

    // Resyncing and clearing.

    [Theory]
    [InlineData("not set up")]
    [InlineData("loading")]
    [InlineData("signed out")]
    [InlineData("unavailable")]
    public async Task Nothing_is_sent_or_removed_unless_the_list_is_showing(string which)
    {
        using var rig = await RigAsync(which);

        await rig.Model.ResyncAsync();
        await rig.Model.ClearAsync(OnePlan(Asset("a")), resync: false);
        await rig.Model.ClearAsync(OnePlan(Asset("a")), resync: true);

        Assert.Equal(0, rig.Sync.CallCount);
        Assert.False(rig.State.Working);
        Assert.Null(rig.State.Notice);
    }

    [Fact]
    public async Task A_second_request_is_ignored_while_one_is_running()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        var running = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Sync.Behaviour = _ => running.Task;

        var first = rig.Model.ResyncAsync();
        Assert.True(rig.State.Working);
        await rig.Model.ResyncAsync().WaitAsync(Patience);
        await rig.Model.ClearAsync(OnePlan(Asset("a")), resync: false).WaitAsync(Patience);
        await rig.Model.ClearAsync(OnePlan(Asset("a")), resync: true).WaitAsync(Patience);

        Assert.Equal(1, rig.Sync.CallCount);
        Assert.Null(rig.State.Notice);
        Assert.True(rig.State.Working);

        running.SetResult(true);
        await first;

        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task Each_request_passes_on_exactly_what_she_was_shown_and_is_not_tied_to_the_page()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"), Asset("b"));
        var plan = OnePlan(Asset("a"), Asset("b"));

        await rig.Model.ResyncAsync();
        await rig.Model.ClearAsync(plan, resync: false);
        await rig.Model.ClearAsync(plan, resync: true);

        var calls = rig.Sync.Calls;
        Assert.Equal(new[] { SyncAction.Resync, SyncAction.Clear, SyncAction.ClearAndResync }, calls.Select(static call => call.Action));
        Assert.Null(calls[0].Assets);
        Assert.Same(plan.Assets, calls[1].Assets);
        Assert.Same(plan.Assets, calls[2].Assets);
        Assert.All(calls, call => Assert.False(call.Token.CanBeCanceled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whether_videos_that_are_only_in_the_library_may_go_is_passed_on_exactly_as_she_chose(bool includeOnlyInLibrary)
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        var plan = new CloudClearPlan([Asset("a")], 1024, 1, 1024, includeOnlyInLibrary);

        await rig.Model.ClearAsync(plan, resync: false);
        await rig.Model.ClearAsync(plan, resync: true);

        Assert.Equal(new[] { SyncAction.Clear, SyncAction.ClearAndResync }, rig.Sync.Calls.Select(static call => call.Action));
        Assert.All(rig.Sync.Calls, call => Assert.Equal(includeOnlyInLibrary, call.IncludesOnlyInLibrary));
    }

    [Fact]
    public async Task A_run_that_the_sync_turns_away_says_something_else_is_running()
    {
        using var rig = await AfterResyncAsync(_ => Task.FromResult(false));

        Assert.Equal(CloudFilesWords.SomethingIsRunning, rig.State.Notice);
        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task A_run_the_library_refuses_says_why_in_the_librarys_own_words()
    {
        using var rig = await AfterResyncAsync(_ => Task.FromException<bool>(new CloudLibraryException(CloudProblemKind.Busy, "Hold on.")));

        Assert.Equal("Hold on.", rig.State.Notice);
        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task A_run_that_fails_for_a_reason_she_should_not_see_says_it_plainly_and_logs_only_its_kind()
    {
        using var rig = await AfterResyncAsync(_ => Task.FromException<bool>(new IOException("secret-detail the app should never show")));

        Assert.Equal(CloudFilesWords.DidNotWork, rig.State.Notice);
        Assert.False(rig.State.Working);
        Assert.True(rig.Log.Has("IOException"));
        Assert.False(rig.Log.Has("secret-detail"));
    }

    [Fact]
    public async Task A_run_that_was_stopped_says_nothing()
    {
        using var rig = await AfterResyncAsync(_ => Task.FromCanceled<bool>(new CancellationToken(true)));

        Assert.Null(rig.State.Notice);
        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task When_a_run_ends_the_library_is_looked_at_again_at_once()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"), Asset("b"));
        rig.Lister.Returns(Asset("a"));

        await rig.Model.ClearAsync(OnePlan(Asset("b")), resync: false);
        await rig.LooksAsync(0, 0);
        await rig.ExpectDueAsync(15);

        Assert.Equal(new[] { "a" }, rig.Ids);
    }

    [Fact]
    public async Task Removing_nothing_says_so_and_asks_nothing_of_the_sync()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        var nothing = new CloudClearPlan([], 0, 0, 0, false);

        await rig.Model.ClearAsync(nothing, resync: false);
        Assert.Equal(CloudFilesWords.NothingToRemove, rig.State.Notice);
        rig.Model.DismissNotice();
        Assert.Null(rig.State.Notice);

        await rig.Model.ClearAsync(nothing, resync: true);

        Assert.Equal(CloudFilesWords.NothingToRemove, rig.State.Notice);
        Assert.Equal(0, rig.Sync.CallCount);
        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task A_missing_plan_is_refused()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        await Assert.ThrowsAsync<ArgumentNullException>(() => rig.Model.ClearAsync(null!, resync: false));

        Assert.Equal(0, rig.Sync.CallCount);
        Assert.False(rig.State.Working);
    }

    [Fact]
    public async Task A_run_that_ends_after_the_page_has_gone_changes_nothing_and_is_not_stopped()
    {
        var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        var running = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Sync.Behaviour = _ => running.Task;
        var work = rig.Model.ResyncAsync();
        Assert.True(rig.State.Working);

        rig.Dispose();
        var changes = rig.Changes;
        running.SetResult(true);
        await work;

        Assert.Equal(changes, rig.Changes);
        Assert.Equal(new[] { 0 }, rig.Lister.Times);
        Assert.Equal(0, rig.Sync.Stops);
    }

    [Fact]
    public async Task Stopping_asks_the_sync_to_stop_whichever_page_started_the_work()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Model.StopWork();

        Assert.Equal(1, rig.Sync.Stops);
    }

    // Opening and closing the page.

    [Fact]
    public void Opening_the_page_listens_to_what_it_shows_and_closing_it_lets_go_of_all_of_it()
    {
        var rig = new CloudFilesRig();
        Assert.Equal(1, rig.Accounts.Listeners);
        Assert.Equal(1, rig.SignIn.Listeners);
        Assert.Equal(1, rig.Sync.Listeners);
        Assert.Equal(1, rig.Activity.Listeners);

        rig.Dispose();
        rig.Dispose();

        Assert.Equal(0, rig.Accounts.Listeners);
        Assert.Equal(0, rig.SignIn.Listeners);
        Assert.Equal(0, rig.Sync.Listeners);
        Assert.Equal(0, rig.Activity.Listeners);
    }

    [Fact]
    public async Task Closing_the_page_ends_a_look_that_is_waiting_for_the_library()
    {
        var rig = new CloudFilesRig();
        rig.Lister.Hold();
        rig.Start();
        await rig.LooksAsync(0);
        var token = Assert.Single(rig.Lister.Tokens);
        Assert.False(token.IsCancellationRequested);

        rig.Dispose();

        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task Closing_the_page_ends_the_wait_for_the_next_look()
    {
        var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        Assert.Equal(1, rig.Time.Waiting);

        rig.Dispose();

        await Checks.UntilAsync(() => rig.Time.Waiting == 0, "the page to stop waiting for its next look");
    }

    [Fact]
    public async Task A_page_that_is_started_after_it_closed_does_nothing()
    {
        var rig = new CloudFilesRig();
        rig.Dispose();

        rig.Start();

        await Checks.StaysAsync(() => rig.Lister.Calls == 0 && rig.Time.Waiting == 0, "a closed page never looks at the library");
    }

    [Fact]
    public async Task Starting_twice_still_keeps_one_loop()
    {
        using var rig = new CloudFilesRig();
        rig.Start();
        rig.Start();
        await rig.ExpectDueAsync(15);
        await Checks.StaysAsync(() => rig.Lister.Calls == 1 && rig.Time.DueTimes.SequenceEqual(new[] { 15 }), "a second loop would look again and wait again");

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(30);

        Assert.Equal(new[] { 0, 15 }, rig.Lister.Times);
    }

    [Fact]
    public async Task Once_the_page_has_closed_nothing_that_happens_changes_it()
    {
        var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        rig.Dispose();
        var changes = rig.Changes;

        rig.Model.SelectFolder(CloudFolder.Videos);
        rig.Model.SetSearch("raid");
        rig.Model.SetSort(CloudSort.Name);
        rig.Model.DismissNotice();
        rig.Model.RefreshNow();
        rig.Accounts.Use(FakeAccounts.OtherLibrary);
        rig.Sync.Show(CloudSyncStatus.Idle with { Busy = true, Current = "A.mp4" });
        rig.Activity.Set(StudioBusy.Streaming);
        rig.SignIn.Raise();
        await rig.Model.SignInAsync();

        await Checks.StaysAsync(() => rig.Changes == changes && rig.Lister.Calls == 1, "a closed page neither changes nor looks");
        Assert.Equal(CloudFolder.All, rig.State.Folder);
    }

    [Fact]
    public void A_page_built_without_something_it_needs_refuses_and_leaves_nothing_listening()
    {
        var time = new WatchedTime();
        var lister = new FakeLister(time);
        var accounts = new FakeAccounts(setUp: true);
        var signIn = new FakeSignIn();
        var activity = new CountedActivity();
        var sync = new FakeSync(activity);
        var logger = new Recorder<CloudFilesModel>(new SharedLog());

        (string Name, Func<CloudFilesModel> Build)[] cases =
        [
            ("lister", () => new CloudFilesModel(null!, accounts, signIn, sync, activity, time, logger)),
            ("account", () => new CloudFilesModel(lister, null!, signIn, sync, activity, time, logger)),
            ("signIn", () => new CloudFilesModel(lister, accounts, null!, sync, activity, time, logger)),
            ("sync", () => new CloudFilesModel(lister, accounts, signIn, null!, activity, time, logger)),
            ("activity", () => new CloudFilesModel(lister, accounts, signIn, sync, null!, time, logger)),
            ("time", () => new CloudFilesModel(lister, accounts, signIn, sync, activity, null!, logger)),
            ("logger", () => new CloudFilesModel(lister, accounts, signIn, sync, activity, time, null!)),
        ];

        foreach (var (name, build) in cases)
        {
            Assert.Equal(name, Assert.Throws<ArgumentNullException>(build).ParamName);
        }

        Assert.Equal(0, accounts.Listeners);
        Assert.Equal(0, signIn.Listeners);
        Assert.Equal(0, sync.Listeners);
        Assert.Equal(0, activity.Listeners);
    }
}
