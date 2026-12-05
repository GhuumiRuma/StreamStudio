using System.Globalization;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Presentation.CloudLibrary;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Tests.Platforms;
using static StreamStudio.Core.Tests.Presentation.CloudLibrary.CloudFilesSample;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>
/// How the Cloud files page keeps itself live: how soon it looks again and why, what it does when the library can't be reached,
/// and that an answer meant for a library she has since left never reaches the screen. The clock is the test's own, so every wait is exact.
/// </summary>
public sealed class CloudFilesModelLoopTests
{
    private const string LibraryDown = "The library is down for a bit.";
    private const string Live = "Your stream is live.";

    private static CloudLibraryException Unavailable() => new(CloudProblemKind.Unavailable, LibraryDown);

    private static CloudLibraryException SignInRequired() => new(CloudProblemKind.SignInRequired, "Sign in first.");

    private static CloudAsset Sending(int minutesAgo) => Asset("sending", state: CloudAssetState.Pending, at: Noon.AddMinutes(-minutesAgo));

    private static TimeSpan Delay(
        CloudFilesPhase phase = CloudFilesPhase.Ready,
        int failures = 0,
        string? waitingFor = null,
        bool busy = false,
        IReadOnlyList<CloudAsset>? listed = null)
    {
        var state = CloudFilesState.Start(true, CloudSyncStatus.Idle with { Busy = busy }, waitingFor) with
        {
            Phase = phase,
            Rows = CloudFilesPresenter.Rows(listed ?? [], new HashSet<string>(), Noon, TimeZoneInfo.Utc, CultureInfo.InvariantCulture),
        };
        return CloudFilesModel.NextDelay(state, failures, Noon);
    }

    // How long to wait.

    [Theory]
    [InlineData(CloudFilesPhase.NotSetUp, 0, 60)]
    [InlineData(CloudFilesPhase.NotSetUp, 3, 60)]
    [InlineData(CloudFilesPhase.SignedOut, 0, 60)]
    [InlineData(CloudFilesPhase.SignedOut, 3, 60)]
    [InlineData(CloudFilesPhase.Loading, 0, 15)]
    [InlineData(CloudFilesPhase.Ready, 0, 15)]
    [InlineData(CloudFilesPhase.Unavailable, 0, 15)]
    [InlineData(CloudFilesPhase.Ready, 1, 15)]
    [InlineData(CloudFilesPhase.Ready, 2, 30)]
    [InlineData(CloudFilesPhase.Ready, 3, 60)]
    [InlineData(CloudFilesPhase.Ready, 4, 60)]
    [InlineData(CloudFilesPhase.Unavailable, 9, 60)]
    public void The_wait_follows_the_phase_and_backs_off_while_looks_keep_failing(CloudFilesPhase phase, int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), Delay(phase, failures));

    [Fact]
    public void Not_being_able_to_see_anything_yet_beats_every_reason_to_look_sooner()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), Delay(CloudFilesPhase.SignedOut, waitingFor: Live, busy: true, listed: [Sending(1)]));
        Assert.Equal(TimeSpan.FromSeconds(60), Delay(CloudFilesPhase.NotSetUp, busy: true));
    }

    [Fact]
    public void Failing_looks_beat_a_live_stream_and_a_busy_sync()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), Delay(failures: 3, waitingFor: Live));
        Assert.Equal(TimeSpan.FromSeconds(30), Delay(failures: 2, busy: true));
    }

    [Fact]
    public void A_live_stream_slows_the_page_down_even_while_files_are_being_sent()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), Delay(waitingFor: Live));
        Assert.Equal(TimeSpan.FromSeconds(30), Delay(waitingFor: Live, busy: true, listed: [Sending(1)]));
    }

    [Fact]
    public void Files_being_sent_are_watched_closely()
    {
        Assert.Equal(TimeSpan.FromSeconds(4), Delay(busy: true));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(359, 4)]
    [InlineData(360, 15)]
    [InlineData(1800, 15)]
    public void A_file_the_library_still_lists_as_sending_is_watched_closely_until_it_looks_given_up_on(int minutesAgo, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), Delay(listed: [Sending(minutesAgo)]));

    [Fact]
    public void A_finished_file_does_not_speed_the_page_up()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), Delay(listed: [Asset("done")]));
    }

    // Without a library, or without a sign-in.

    [Fact]
    public async Task Without_a_library_it_asks_nothing_and_checks_again_every_minute()
    {
        using var rig = new CloudFilesRig(setUp: false);
        rig.Start();
        await rig.ExpectDueAsync(60);
        Assert.Equal(CloudFilesPhase.NotSetUp, rig.State.Phase);
        Assert.Equal(0, rig.Lister.Calls);

        await rig.AdvanceToAsync(60);
        await rig.ExpectDueAsync(120);

        Assert.Equal(0, rig.Lister.Calls);
    }

    [Fact]
    public async Task Setting_the_library_up_while_the_page_is_open_looks_at_once()
    {
        using var rig = new CloudFilesRig(setUp: false);
        rig.Start();
        await rig.ExpectDueAsync(60);
        var listing = rig.Lister.Hold();

        rig.Accounts.SetUp(true);
        await rig.LooksAsync(0);
        Assert.Equal(CloudFilesPhase.Loading, rig.State.Phase);

        listing.SetResult(FakeLister.Listing(Asset("a")));
        await rig.ExpectDueAsync(15);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Equal(new[] { "a" }, rig.Ids);
    }

    [Fact]
    public async Task Clearing_the_setup_empties_the_page_and_stops_asking()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Accounts.SetUp(false);
        await rig.ExpectDueAsync(60);

        Assert.Equal(CloudFilesPhase.NotSetUp, rig.State.Phase);
        Assert.Empty(rig.State.Rows);
        Assert.Equal(new[] { 0 }, rig.Lister.Times);
    }

    [Fact]
    public async Task When_nobody_is_signed_in_it_says_so_and_looks_again_soon_after_a_sign_in()
    {
        using var rig = new CloudFilesRig();
        rig.Lister.Fails(SignInRequired());
        rig.Start();
        await rig.ExpectDueAsync(60);
        Assert.Equal(CloudFilesPhase.SignedOut, rig.State.Phase);
        Assert.Empty(rig.State.Rows);
        Assert.Null(rig.State.Problem);

        rig.Lister.Returns(Asset("a"));
        rig.SignIn.Raise();
        await rig.ExpectDueAsync(2);
        Assert.Equal(new[] { 0 }, rig.Lister.Times);

        await rig.AdvanceToAsync(2);
        await rig.ExpectDueAsync(17);

        Assert.Equal(new[] { 0, 2 }, rig.Lister.Times);
        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Equal(new[] { "a" }, rig.Ids);
    }

    [Fact]
    public async Task Being_signed_out_of_a_library_that_showed_a_list_empties_the_page()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        rig.Lister.Fails(SignInRequired());

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(75);

        Assert.Equal(CloudFilesPhase.SignedOut, rig.State.Phase);
        Assert.Empty(rig.State.Rows);
        Assert.Null(rig.State.UpdatedAt);
        Assert.Null(rig.State.Problem);
    }

    // The live list.

    [Fact]
    public async Task The_list_is_looked_at_again_every_fifteen_seconds_and_looking_only_asks()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        Assert.Equal(new[] { 0 }, rig.Lister.Times);
        Assert.Equal<DateTimeOffset?>(rig.Time.At(0), rig.State.UpdatedAt);

        await rig.AdvanceToAsync(15);
        await rig.AdvanceToAsync(30);
        await rig.AdvanceToAsync(45);
        await rig.ExpectDueAsync(60);
        Assert.Equal(new[] { 0, 15, 30, 45 }, rig.Lister.Times);
        Assert.Equal<DateTimeOffset?>(rig.Time.At(0), rig.State.UpdatedAt);

        await rig.AdvanceToAsync(60);
        await rig.ExpectDueAsync(75);
        Assert.Equal<DateTimeOffset?>(rig.Time.At(60), rig.State.UpdatedAt);
        Assert.Equal(0, rig.Sync.CallCount);
        Assert.Equal(0, rig.Sync.Stops);
    }

    [Fact]
    public async Task A_look_that_finds_the_same_files_changes_nothing_on_screen()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"), Asset("b"));
        var rows = rig.State.Rows;
        var changes = rig.Changes;

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(30);

        Assert.Same(rows, rig.State.Rows);
        Assert.Equal(changes, rig.Changes);
    }

    [Fact]
    public async Task A_file_that_is_still_arriving_is_watched_every_four_seconds_until_it_is_in()
    {
        using var rig = new CloudFilesRig();
        rig.Lister.Returns(Asset("a", state: CloudAssetState.Pending, at: rig.Time.At(-60)));
        rig.Start();
        await rig.ExpectDueAsync(4);
        Assert.False(rig.State.Rows[0].Ready);

        await rig.AdvanceToAsync(4);
        await rig.ExpectDueAsync(8);
        rig.Lister.Returns(Asset("a"));
        await rig.AdvanceToAsync(8);
        await rig.ExpectDueAsync(23);

        Assert.True(rig.State.Rows[0].Ready);
        Assert.Equal(new[] { 0, 4, 8 }, rig.Lister.Times);
    }

    [Fact]
    public async Task Files_the_sync_says_are_on_this_pc_are_marked_so_and_the_mark_follows_every_look()
    {
        using var rig = new CloudFilesRig();
        rig.Sync.HaveOnThisPc("a");
        rig.Lister.Returns(Asset("a"), Asset("b"));
        rig.Start();
        await rig.ExpectDueAsync(15);
        Assert.Contains(rig.State.Rows, row => row.AssetId == "a" && row.OnThisPc);
        Assert.Contains(rig.State.Rows, row => row.AssetId == "b" && row.OnlyInLibrary);

        rig.Sync.HaveOnThisPc("a", "b");
        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(30);

        Assert.All(rig.State.Rows, row => Assert.True(row.OnThisPc));
    }

    [Fact]
    public async Task What_she_chose_to_see_is_kept_through_every_look()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        rig.Model.SelectFolder(CloudFolder.Clips);
        rig.Model.SetSearch("raid");
        rig.Model.SetSort(CloudSort.Largest);

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(30);

        Assert.Equal(CloudFolder.Clips, rig.State.Folder);
        Assert.Equal("raid", rig.State.Search);
        Assert.Equal(CloudSort.Largest, rig.State.Sort);

        rig.Model.SetSearch(null);
        Assert.Equal("", rig.State.Search);
    }

    // When the library can't be reached.

    [Fact]
    public async Task When_the_first_look_fails_the_page_says_why_and_tries_again_less_and_less_often()
    {
        using var rig = new CloudFilesRig();
        rig.Lister.Fails(Unavailable());
        rig.Start();
        await rig.ExpectDueAsync(15);

        Assert.Equal(CloudFilesPhase.Unavailable, rig.State.Phase);
        Assert.Equal(LibraryDown, rig.State.Problem);
        Assert.Empty(rig.State.Rows);
        Assert.Null(rig.State.UpdatedAt);

        await rig.AdvanceToAsync(15);
        await rig.AdvanceToAsync(45);
        await rig.AdvanceToAsync(105);
        await rig.ExpectDueAsync(165);
        Assert.Equal(new[] { 0, 15, 45, 105 }, rig.Lister.Times);

        rig.Lister.Returns(Asset("a"));
        await rig.AdvanceToAsync(165);
        await rig.ExpectDueAsync(180);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Null(rig.State.Problem);
        Assert.Equal(new[] { "a" }, rig.Ids);
        Assert.Equal<DateTimeOffset?>(rig.Time.At(120), rig.State.UpdatedAt);
    }

    [Fact]
    public async Task A_failing_look_keeps_the_list_that_is_showing_and_a_later_one_clears_the_reason()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"), Asset("b"));
        var rows = rig.State.Rows;
        var updatedAt = rig.State.UpdatedAt;
        rig.Lister.Fails(Unavailable());

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(30);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Same(rows, rig.State.Rows);
        Assert.Equal(updatedAt, rig.State.UpdatedAt);
        Assert.Equal(LibraryDown, rig.State.Problem);

        rig.Lister.Returns(Asset("a"), Asset("b"), Asset("c"));
        await rig.AdvanceToAsync(30);
        await rig.ExpectDueAsync(45);

        Assert.Null(rig.State.Problem);
        Assert.Equal(new[] { "a", "b", "c" }, rig.Ids.Order());
    }

    [Fact]
    public async Task A_look_that_fails_for_a_reason_she_should_not_see_says_it_plainly_and_logs_only_its_kind()
    {
        using var rig = new CloudFilesRig();
        rig.Lister.Fails(new InvalidOperationException("secret-detail the app should never show"));
        rig.Start();
        await rig.ExpectDueAsync(15);

        Assert.Equal(CloudFilesWords.CouldNotReach, rig.State.Problem);
        Assert.True(rig.Log.Has("InvalidOperationException"));
        Assert.False(rig.Log.Has("secret-detail"));
    }

    [Fact]
    public async Task Asking_for_a_fresh_look_that_fails_stops_the_working_sign_and_says_why()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        rig.Lister.Fails(Unavailable());

        rig.Model.RefreshNow();
        await rig.UntilAsync(state => state.Problem is not null, "the page to say why");

        Assert.False(rig.State.Refreshing);
        Assert.Equal(LibraryDown, rig.State.Problem);
    }

    // Looking soon after something changes, but not too soon.

    [Fact]
    public async Task However_many_things_change_at_once_the_library_is_looked_at_once_and_not_sooner_than_two_seconds_after_the_last_look()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Sync.Show(CloudSyncStatus.Idle with { Sent = 1 });
        rig.Sync.Show(CloudSyncStatus.Idle with { Sent = 2 });
        rig.Sync.Show(CloudSyncStatus.Idle with { Sent = 3 });
        await rig.ExpectDueAsync(2);
        await Checks.StaysAsync(() => rig.Lister.Calls == 1, "no second look before two seconds have passed");

        await rig.AdvanceToAsync(2);
        await rig.ExpectDueAsync(17);

        Assert.Equal(new[] { 0, 2 }, rig.Lister.Times);
    }

    [Fact]
    public async Task How_far_a_file_has_got_changes_what_is_shown_but_not_when_the_page_looks()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Sync.Show(CloudSyncStatus.Idle with { SentBytes = 10, TotalBytes = 100 });

        Assert.Equal(10, rig.State.Sync.SentBytes);
        Assert.Equal(100, rig.State.Sync.TotalBytes);
        await Checks.StaysAsync(() => rig.Lister.Calls == 1 && rig.Time.DueTimes.SequenceEqual(new[] { 15 }), "the page keeps to its own timer");
    }

    [Fact]
    public async Task While_the_sync_is_busy_the_list_is_looked_at_every_four_seconds_and_slows_down_when_it_stops()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Sync.Show(CloudSyncStatus.Idle with { Busy = true, Current = "A.mp4" });
        await rig.AdvanceToAsync(2);
        await rig.AdvanceToAsync(6);
        await rig.ExpectDueAsync(10);

        rig.Sync.Show(CloudSyncStatus.Idle);
        await rig.AdvanceToAsync(8);
        await rig.ExpectDueAsync(23);

        Assert.Equal(new[] { 0, 2, 6, 8 }, rig.Lister.Times);
    }

    [Fact]
    public async Task Asking_for_a_fresh_look_shows_it_is_working_and_looks_at_once()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        var listing = rig.Lister.Hold();

        rig.Model.RefreshNow();
        Assert.True(rig.State.Refreshing);
        await rig.LooksAsync(0, 0);
        Assert.True(rig.State.Refreshing);

        listing.SetResult(FakeLister.Listing(Asset("a")));
        await rig.UntilAsync(state => !state.Refreshing, "the page to say it is done");
        await rig.ExpectDueAsync(15);
    }

    [Fact]
    public async Task Asking_for_a_fresh_look_without_a_library_shows_nothing_working()
    {
        using var rig = new CloudFilesRig(setUp: false);
        rig.Start();
        await rig.ExpectDueAsync(60);

        rig.Model.RefreshNow();

        await Checks.StaysAsync(() => !rig.State.Refreshing, "there is nothing to look at");
    }

    // An answer for a library she has since left.

    [Fact]
    public async Task A_list_that_arrives_late_from_the_old_library_is_not_shown()
    {
        using var rig = new CloudFilesRig();
        var old = rig.Lister.Hold();
        rig.Start();
        await rig.LooksAsync(0);

        rig.Lister.Returns(Asset("new"));
        rig.Accounts.Use(FakeAccounts.OtherLibrary);
        old.SetResult(FakeLister.Listing(Asset("old")));
        await rig.LooksAsync(0, 0);
        await rig.ExpectDueAsync(15);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Equal(new[] { "new" }, rig.Ids);
        Assert.All(rig.Seen, state => Assert.DoesNotContain(state.Rows, row => row.AssetId == "old"));
    }

    [Fact]
    public async Task A_failure_that_arrives_late_from_the_old_library_is_not_shown()
    {
        using var rig = new CloudFilesRig();
        var first = rig.Lister.Hold();
        rig.Start();
        await rig.LooksAsync(0);

        var second = rig.Lister.Hold();
        rig.Accounts.Use(FakeAccounts.OtherLibrary);
        first.SetException(Unavailable());
        await rig.LooksAsync(0, 0);

        Assert.Equal(CloudFilesPhase.Loading, rig.State.Phase);
        Assert.Null(rig.State.Problem);
        Assert.All(rig.Seen, state => Assert.Null(state.Problem));

        second.SetResult(FakeLister.Listing(Asset("new")));
        await rig.ExpectDueAsync(15);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
        Assert.Null(rig.State.Problem);
        Assert.Equal(new[] { "new" }, rig.Ids);
    }

    [Fact]
    public async Task Switching_library_empties_the_page_at_once_and_keeps_what_she_chose_to_see()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));
        rig.Model.SelectFolder(CloudFolder.Sounds);
        rig.Model.SetSearch("rain");
        rig.Model.SetSort(CloudSort.Name);
        Assert.Equal(1024, rig.State.UsedBytes);
        rig.Lister.Hold();

        rig.Accounts.Use(FakeAccounts.OtherLibrary);
        await rig.LooksAsync(0, 0);

        var state = rig.State;
        Assert.Equal(CloudFilesPhase.Loading, state.Phase);
        Assert.Empty(state.Rows);
        Assert.Equal(0, state.UsedBytes);
        Assert.Equal(0, state.LimitBytes);
        Assert.Null(state.UpdatedAt);
        Assert.Equal(CloudFolder.Sounds, state.Folder);
        Assert.Equal("rain", state.Search);
        Assert.Equal(CloudSort.Name, state.Sort);
    }

    // What the sync and the stream are doing.

    [Fact]
    public void A_message_the_sync_left_from_before_the_page_opened_is_not_shown_as_news()
    {
        var before = CloudSyncStatus.Idle with { Busy = true, Current = "A.mp4", Message = "Old news." };
        using var rig = new CloudFilesRig(sync: before);

        Assert.Null(rig.State.Sync.Message);
        Assert.True(rig.State.Sync.Busy);
        Assert.Equal("A.mp4", rig.State.Sync.Current);

        rig.Sync.Show(before with { Current = "B.mp4" });
        Assert.Null(rig.State.Sync.Message);
        Assert.Equal("B.mp4", rig.State.Sync.Current);

        rig.Sync.Show(before with { Current = "B.mp4", Message = "Fresh news." });
        Assert.Equal("Fresh news.", rig.State.Sync.Message);

        rig.Sync.Show(before with { Current = "C.mp4" });
        Assert.Equal("Old news.", rig.State.Sync.Message);
    }

    [Fact]
    public async Task While_a_stream_is_live_the_page_says_so_at_once_and_looks_every_thirty_seconds()
    {
        using var rig = await CloudFilesRig.ReadyAsync(Asset("a"));

        rig.Activity.Set(StudioBusy.Streaming);

        Assert.NotNull(rig.State.WaitingFor);
        Assert.Equal(rig.Sync.WaitingFor, rig.State.WaitingFor);
        await Checks.StaysAsync(() => rig.Lister.Calls == 1 && rig.Time.DueTimes.SequenceEqual(new[] { 15 }), "going live does not make the page look");

        await rig.AdvanceToAsync(15);
        await rig.ExpectDueAsync(45);

        rig.Activity.Set(StudioBusy.Nothing);
        Assert.Null(rig.State.WaitingFor);
        await rig.AdvanceToAsync(45);
        await rig.ExpectDueAsync(60);
    }

    [Fact]
    public async Task A_page_opened_during_a_recording_starts_out_saying_so()
    {
        using var rig = new CloudFilesRig(busy: StudioBusy.Recording);
        Assert.NotNull(rig.State.WaitingFor);

        rig.Start();
        await rig.ExpectDueAsync(30);

        Assert.Equal(CloudFilesPhase.Ready, rig.State.Phase);
    }
}
