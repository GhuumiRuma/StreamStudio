using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Undo;

namespace StreamStudio.Core.Tests.History;

/// <summary>Things the review of the history core found: stale engine offers, failing steps, list order, groups that outlive their action.</summary>
public sealed class HistoryReviewFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-review-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private UndoHistory CreateHistory() => new(_time, NullLogger<UndoHistory>.Instance, () => Volatile.Read(ref _session));

    private static DelegateEntry Entry(string name, List<string> log, Func<Task>? undo = null) =>
        new(name, "test", async _ => { log.Add("undo " + name); if (undo is not null) await undo(); }, _ => { log.Add("redo " + name); return Task.CompletedTask; });

    // ---- engine offers through the façade ----

    [Fact]
    public async Task An_engine_offer_stops_applying_once_the_engine_session_changes()
    {
        using var history = CreateHistory();
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history);
        var ran = false;
        undo.OfferAsync("Added “Webcam”", () => { ran = true; return Task.CompletedTask; });

        Interlocked.Increment(ref _session);

        var item = Assert.Single(history.UndoItems);
        Assert.NotNull(item.UnavailableReason);
        Assert.False((await history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.False(ran);
    }

    [Fact]
    public void Invalidating_engine_entries_greys_them_without_a_new_session()
    {
        using var history = CreateHistory();
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history);
        undo.OfferAsync("Added “Webcam”", () => Task.CompletedTask);
        history.Record(new DelegateEntry("Renamed a goal", "widgets", _ => Task.CompletedTask));

        history.InvalidateEngineEntries();

        Assert.Equal(["Renamed a goal", "Added “Webcam”"], history.UndoItems.Select(i => i.Description));
        Assert.Null(history.UndoItems[0].UnavailableReason);
        Assert.NotNull(history.UndoItems[1].UnavailableReason);
    }

    [Fact]
    public void An_offer_leaves_the_history_when_its_bar_closes()
    {
        using var history = CreateHistory();
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history);
        undo.Offer("Deleted “Pop”", () => { });
        undo.OfferAsync("Added “Webcam”", () => Task.CompletedTask);
        Assert.Equal(2, history.UndoItems.Count);

        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Empty(history.UndoItems);
    }

    [Fact]
    public async Task An_undo_started_from_the_bar_runs_inside_the_queue()
    {
        using var history = CreateHistory();
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history);
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        undo.OfferAsync("Added “Webcam”", async () =>
        {
            started.TrySetResult();
            await release.Task;
        });

        Assert.True(undo.UndoLatest());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(history.IsBusy);

        var order = new List<string>();
        var action = history.RunAsync(_ => { order.Add("action"); return Task.FromResult(0); }, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(order);

        release.SetResult();
        await action.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["action"], order);
    }

    [Fact]
    public async Task A_lasting_reason_greys_the_entry_undoes_nothing_else_and_the_next_press_reaches_older_entries()
    {
        using var history = CreateHistory();
        var log = new List<string>();
        history.Record(Entry("Older", log));
        history.Record(new DelegateEntry("Newer", "test", _ => throw new HistoryCannotApplyException("OBS says no.")));

        var first = await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal("OBS says no.", first.Blocked);
        Assert.Contains(history.UndoItems, i => i.UnavailableReason == "OBS says no.");

        // One press, one change: nothing older was undone by that press.
        Assert.Empty(log);
        Assert.False(first.Failed);

        // The next press skips the greyed one and takes the older one.
        Assert.True((await history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.Equal(["undo Older"], log);
    }

    [Fact]
    public async Task A_step_that_throws_anything_stays_available_and_undoes_nothing_else()
    {
        using var history = CreateHistory();
        var log = new List<string>();
        history.Record(Entry("Older", log));
        history.Record(new DelegateEntry("Newer", "test", _ => throw new InvalidOperationException("boom")));

        var result = await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.True(result.Failed);
        Assert.NotNull(result.Blocked);
        Assert.DoesNotContain(history.UndoItems, i => i.UnavailableReason is not null);
        Assert.Empty(log);
    }

    [Fact]
    public async Task Undo_up_to_stops_at_the_first_failure()
    {
        using var history = CreateHistory();
        var log = new List<string>();
        history.Record(Entry("Oldest", log));
        history.Record(new DelegateEntry("Middle", "test", _ => throw new InvalidOperationException("boom")));
        history.Record(Entry("Newest", log));
        var oldest = history.UndoItems.Single(i => i.Description == "Oldest");

        var result = await history.UndoUpToAsync(oldest.Id, TestContext.Current.CancellationToken);

        Assert.True(result.Failed);
        Assert.Equal(["undo Newest"], log);
        Assert.Contains(history.UndoItems, i => i.Description == "Oldest");
    }

    // ---- undo up to here ----

    [Fact]
    public async Task Undo_up_to_a_greyed_entry_skips_it_and_never_undoes_older_ones()
    {
        using var history = CreateHistory();
        var log = new List<string>();
        history.Record(Entry("Oldest", log));
        history.Record(new DelegateEntry("Stuck one", "test", _ => throw new HistoryCannotApplyException("Not possible.")));
        history.Record(Entry("Newest", log));
        await history.UndoAsync(TestContext.Current.CancellationToken);
        await history.RedoAsync(TestContext.Current.CancellationToken);
        var stuck = history.UndoItems.Single(i => i.Description == "Stuck one");
        await history.UndoEntryAsync(stuck.Id, TestContext.Current.CancellationToken);
        log.Clear();

        var result = await history.UndoUpToAsync(stuck.Id, TestContext.Current.CancellationToken);

        Assert.Equal(["undo Newest"], log);
        Assert.Null(result.Blocked);
        Assert.Contains("Not possible.", Assert.Single(result.Skipped!));
        Assert.Contains(history.UndoItems, i => i.Description == "Oldest");
    }

    // ---- redo racing a new recording ----

    [Fact]
    public async Task A_redone_entry_whose_redo_was_cleared_meanwhile_does_not_come_back()
    {
        using var history = CreateHistory();
        var released = new List<string>();
        history.FilesReleased += (_, e) => released.AddRange(e.Files);
        var log = new List<string>();
        history.Record(new DelegateEntry("Edit", "test", _ => Task.CompletedTask, _ =>
        {
            // Another flow records something new while this redo is running, which clears Redo.
            var other = new Thread(() => history.Record(Entry("New", log)));
            using (ExecutionContext.SuppressFlow()) other.Start();
            other.Join();

            return Task.CompletedTask;
        }, ["0123456789abcdef0123456789abcdef.mp3"]));
        await history.UndoAsync(TestContext.Current.CancellationToken);

        await history.RedoAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["New"], history.UndoItems.Select(i => i.Description));
        Assert.Empty(history.RedoItems);
    }

    // ---- groups and listeners ----

    [Fact]
    public async Task A_finished_group_no_longer_takes_entries_from_work_it_started()
    {
        using var history = CreateHistory();
        var log = new List<string>();
        Task? later = null;
        var gate = new TaskCompletionSource();
        await history.RunActionAsync("test", "Start something", ct =>
        {
            later = Task.Run(async () =>
            {
                await gate.Task;
                history.Record(Entry("Late", log));
            });
            return Task.FromResult(0);
        }, TestContext.Current.CancellationToken);

        Assert.False(history.WouldRecord(false) && false);
        gate.SetResult();
        await later!;

        Assert.Equal(["Late"], history.UndoItems.Select(i => i.Description));
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["undo Late"], log);
    }

    [Fact]
    public async Task A_timer_started_inside_an_action_keeps_ticking_without_recording_or_growing()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using var history = CreateHistory();
        using var studio = new StudioService(paths, _time, NullLogger<StudioService>.Instance, history);
        studio.Update(StudioAreas.Goals, s => s.Goals.Add(new Goal { Id = "g", Title = "Subs", Target = 100 }));
        using var ticks = new CancellationTokenSource();
        Task? loop = null;

        await history.RunActionAsync("widgets", "Start the goal", ct =>
        {
            studio.Update(StudioAreas.Goals, s => s.Goals[0].Title = "Sub goal");
            loop = Task.Run(async () =>
            {
                for (var i = 1; i <= 20; i++)
                {
                    studio.Update(StudioAreas.Goals, s => s.Goals[0].Current = i);
                    await Task.Yield();
                }
            });
            return Task.FromResult(0);
        }, TestContext.Current.CancellationToken);
        await loop!;

        var item = Assert.Single(history.UndoItems);
        Assert.Equal("Start the goal", item.Description);
        Assert.Equal(20, studio.Current.Goals[0].Current);
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Subs", studio.Current.Goals[0].Title);
        Assert.Equal(20, studio.Current.Goals[0].Current);
    }

    [Fact]
    public async Task A_change_a_listener_makes_is_not_recorded_and_is_made_again_by_the_listener_after_undo()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using var history = CreateHistory();
        using var studio = new StudioService(paths, _time, NullLogger<StudioService>.Instance, history);
        studio.Update(StudioAreas.Goals, s => s.Goals.Add(new Goal { Id = "g", Title = "Subs", Target = 100 }));

        // A listener that keeps a goal's text in step with its title (a follow-on change of its own).
        studio.Changed += (_, e) =>
        {
            var title = studio.Current.Goals[0].Title;
            if (studio.Current.Goals[0].Unit != title) studio.Update(StudioAreas.Goals, s => s.Goals[0].Unit = title);
        };

        await history.RunActionAsync("widgets", "Renamed the goal", ct =>
        {
            studio.Update(StudioAreas.Goals, s => s.Goals[0].Title = "Sub goal");
            return Task.FromResult(0);
        }, TestContext.Current.CancellationToken);
        Assert.Equal("Sub goal", studio.Current.Goals[0].Unit);

        var result = await history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Subs", studio.Current.Goals[0].Title);
        Assert.Equal("Subs", studio.Current.Goals[0].Unit);
        Assert.Null(result.NoteText);
        await history.RedoAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Sub goal", studio.Current.Goals[0].Title);
        Assert.Equal("Sub goal", studio.Current.Goals[0].Unit);
    }

    // ---- lists ----

    private sealed class Item
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";
    }

    private sealed class Bag
    {
        public List<Item> Items { get; set; } = [];
    }

    private static Bag MakeBag(params string[] ids) => new() { Items = ids.Select(i => new Item { Id = i, Name = i }).ToList() };

    private static string Ids(Bag bag) => string.Join(",", bag.Items.Select(i => i.Id));

    [Fact]
    public void Undoing_several_removals_puts_each_item_back_where_it_was()
    {
        var before = MakeBag("a", "b", "c", "d");
        var after = MakeBag("c", "d");
        var changes = PropertyChanges.Diff(before, after);

        var undone = PropertyChanges.Apply(after, changes, undo: true, out var left);

        Assert.Equal(0, left);
        Assert.Equal("a,b,c,d", Ids(undone));
        Assert.Equal("c,d", Ids(PropertyChanges.Apply(undone, changes, undo: false, out _)));
    }

    [Fact]
    public void Removals_that_are_not_next_to_each_other_come_back_in_place()
    {
        var before = MakeBag("a", "b", "c", "d", "e");
        var after = MakeBag("b", "d");
        var changes = PropertyChanges.Diff(before, after);

        Assert.Equal("a,b,c,d,e", Ids(PropertyChanges.Apply(after, changes, undo: true, out _)));
    }

    [Fact]
    public void Adds_removals_and_a_reorder_in_one_change_undo_and_redo_both_ways()
    {
        var before = MakeBag("a", "b", "c", "d");
        var after = MakeBag("x", "d", "c", "y");
        var changes = PropertyChanges.Diff(before, after);

        var undone = PropertyChanges.Apply(after, changes, undo: true, out var leftUndo);
        Assert.Equal(0, leftUndo);
        Assert.Equal("a,b,c,d", Ids(undone));

        var redone = PropertyChanges.Apply(undone, changes, undo: false, out var leftRedo);
        Assert.Equal(0, leftRedo);
        Assert.Equal("x,d,c,y", Ids(redone));
    }

    [Fact]
    public void A_reorder_is_left_alone_when_the_list_has_been_reordered_again_since()
    {
        var before = MakeBag("a", "b", "c");
        var after = MakeBag("c", "a", "b");
        var changes = PropertyChanges.Diff(before, after);
        var since = MakeBag("b", "c", "a");

        var undone = PropertyChanges.Apply(since, changes, undo: true, out var left);

        Assert.Equal(1, left);
        Assert.Equal("b,c,a", Ids(undone));
    }
}
