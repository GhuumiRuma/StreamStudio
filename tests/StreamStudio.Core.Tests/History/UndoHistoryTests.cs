using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.History;

/// <summary>The one global history: order, groups, merging, the limit, one change at a time, and engine sessions.</summary>
public sealed class UndoHistoryTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    private UndoHistory Create() => new(_time, NullLogger<UndoHistory>.Instance, () => Volatile.Read(ref _session));

    private static DelegateEntry Entry(string name, string area, List<string> log, IReadOnlyCollection<string>? files = null) =>
        new(name, area, _ => { log.Add("undo " + name); return Task.CompletedTask; }, _ => { log.Add("redo " + name); return Task.CompletedTask; }, files);

    [Fact]
    public void A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        var log = new CaptureLogger<UndoHistory>();
        using var history = new UndoHistory(_time, log, () => Volatile.Read(ref _session));
        var later = 0;
        history.Changed += (sender, _) =>
        {
            Assert.Same(history, sender);
            throw new InvalidOperationException("The page broke.");
        };
        history.Changed += (_, _) => later++;
        history.FilesReleased += (_, _) => throw new InvalidOperationException("The clean-up broke.");

        history.Record(Entry("Move camera", "layout", []));
        history.ReleaseFiles(["media-1"]);

        Assert.Single(history.UndoItems);
        Assert.Equal(0, later);
        Assert.Contains(log.Messages, m => m.StartsWith("Warning: A history listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
        Assert.Contains(log.Messages, m => m.StartsWith("Warning: File clean-up after a change could not start.", StringComparison.Ordinal) && m.Contains("The clean-up broke.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Changes_in_different_areas_are_undone_one_at_a_time_in_the_order_they_happened()
    {
        using var history = Create();
        var log = new List<string>();
        history.Record(Entry("Move camera", "layout", log));
        history.Record(Entry("Rename goal", "widgets", log));
        history.Record(Entry("Move title", "layout", log));

        Assert.True((await history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.True((await history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.True((await history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.Equal(["undo Move title", "undo Rename goal", "undo Move camera"], log);

        log.Clear();
        await history.RedoAsync(TestContext.Current.CancellationToken);
        await history.RedoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["redo Move camera", "redo Rename goal"], log);
    }

    [Fact]
    public async Task An_action_that_changes_several_things_makes_one_entry()
    {
        using var history = Create();
        var log = new List<string>();
        await history.RunActionAsync("widgets", "Add a goal and a sticker", ct =>
        {
            history.Record(Entry("a", "widgets", log));
            history.Record(Entry("b", "widgets", log));
            return Task.FromResult(0);
        }, TestContext.Current.CancellationToken);

        var item = Assert.Single(history.UndoItems);
        Assert.Equal("Add a goal and a sticker", item.Description);

        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["undo b", "undo a"], log);
        Assert.Empty(history.UndoItems);
        Assert.Single(history.RedoItems);
    }

    [Fact]
    public async Task An_action_that_changes_nothing_makes_no_entry()
    {
        using var history = Create();
        await history.RunActionAsync("widgets", "Nothing", _ => Task.FromResult(0), TestContext.Current.CancellationToken);
        Assert.Empty(history.UndoItems);
    }

    [Fact]
    public async Task A_failed_action_keeps_what_it_already_changed_as_an_entry()
    {
        using var history = Create();
        var log = new List<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => history.RunActionAsync<int>("widgets", "Half done", _ =>
        {
            history.Record(Entry("first part", "widgets", log));
            throw new InvalidOperationException("fails");
        }, TestContext.Current.CancellationToken));

        Assert.Single(history.UndoItems);
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["undo first part"], log);
    }

    [Fact]
    public async Task Entries_with_the_same_key_close_together_merge_and_a_pause_starts_a_new_one()
    {
        using var history = Create();
        var steps = new List<int>();
        history.Record(new CountingEntry("Nudge", "k", 1, steps));
        _time.Advance(TimeSpan.FromMilliseconds(500));
        history.Record(new CountingEntry("Nudge", "k", 1, steps));
        Assert.Single(history.UndoItems);

        _time.Advance(TimeSpan.FromSeconds(2));
        history.Record(new CountingEntry("Nudge", "k", 1, steps));
        Assert.Equal(2, history.UndoItems.Count);

        history.Record(new CountingEntry("Other", "other", 1, steps));
        Assert.Equal(3, history.UndoItems.Count);

        await history.UndoAsync(TestContext.Current.CancellationToken);
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal([1, 1], steps);
    }

    [Fact]
    public async Task A_merge_that_ends_where_it_began_leaves_nothing_to_undo()
    {
        using var history = Create();
        history.Record(new CountingEntry("Up", "k", 1, []));
        history.Record(new CountingEntry("Down", "k", -1, []));
        Assert.Empty(history.UndoItems);
        Assert.Null(history.NextUndo);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_new_change_empties_redo()
    {
        using var history = Create();
        var log = new List<string>();
        history.Record(Entry("one", "widgets", log));
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Single(history.RedoItems);

        history.Record(Entry("two", "layout", log));
        Assert.Empty(history.RedoItems);
        Assert.False((await history.RedoAsync(TestContext.Current.CancellationToken)).Done);
    }

    [Fact]
    public void The_history_keeps_100_entries_and_lets_go_of_the_oldest_files()
    {
        using var history = Create();
        var released = new List<string>();
        history.FilesReleased += (_, e) => released.AddRange(e.Files);
        for (var i = 0; i < 101; i++)
        {
            history.Record(new DelegateEntry("Change " + i, "widgets", _ => Task.CompletedTask, files: i == 0 ? ["0123456789abcdef0123456789abcdef.png"] : null));
        }

        Assert.Equal(100, history.UndoItems.Count);
        Assert.Equal("Change 100", history.UndoItems[0].Description);
        Assert.Equal("Change 1", history.UndoItems[^1].Description);
        Assert.Equal(["0123456789abcdef0123456789abcdef.png"], released);
        Assert.False(history.IsFileReferenced("0123456789abcdef0123456789abcdef.png"));
    }

    [Fact]
    public async Task Nothing_is_recorded_while_an_undo_or_redo_replays()
    {
        using var history = Create();
        history.Record(new DelegateEntry("Change", "widgets", _ =>
        {
            history.Record(new DelegateEntry("Echo", "widgets", _ => Task.CompletedTask));
            return Task.CompletedTask;
        }, _ =>
        {
            history.Record(new DelegateEntry("Echo", "widgets", _ => Task.CompletedTask));
            return Task.CompletedTask;
        }));

        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Empty(history.UndoItems);
        await history.RedoAsync(TestContext.Current.CancellationToken);
        Assert.Single(history.UndoItems);
        Assert.Empty(history.RedoItems);
    }

    [Fact]
    public async Task An_undo_waits_for_an_action_that_is_running()
    {
        using var history = Create();
        var log = new List<string>();
        history.Record(Entry("old", "widgets", log));

        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var action = history.RunActionAsync("widgets", "Slow action", async _ =>
        {
            started.SetResult();
            await release.Task;
            log.Add("action done");
            history.Record(Entry("slow", "widgets", log));
            return 0;
        }, TestContext.Current.CancellationToken);
        await started.Task;

        var undo = history.UndoAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(history.IsBusy);
        Assert.False(undo.IsCompleted);
        Assert.Empty(log);

        release.SetResult();
        await action;
        var result = await undo;
        Assert.True(result.Done);

        // The undo ran after the action, so it took back the action's entry, not the older one.
        Assert.Equal(["action done", "undo slow"], log);
        Assert.False(history.IsBusy);
    }

    [Fact]
    public async Task Pending_drags_are_sent_before_an_action_runs()
    {
        using var history = Create();
        var log = new List<string>();
        using var registration = history.AddPendingFlush(() => { log.Add("flush"); return Task.CompletedTask; });
        await history.RunAsync(_ => { log.Add("action"); return Task.FromResult(0); }, TestContext.Current.CancellationToken);
        Assert.Equal(["flush", "action"], log);
    }

    [Fact]
    public async Task Entries_from_an_earlier_engine_session_are_greyed_with_a_reason_and_stay_in_the_list()
    {
        using var history = Create();
        var log = new List<string>();
        history.Record(Entry("Move title", "widgets", log));
        history.Record(new DelegateEntry("Move camera", "layout", _ => { log.Add("undo camera"); return Task.CompletedTask; }) { UsesEngine = true });

        Assert.True(history.UndoItems[0].Available);
        Interlocked.Increment(ref _session);

        var items = history.UndoItems;
        Assert.Equal(2, items.Count);
        Assert.False(items[0].Available);
        Assert.False(string.IsNullOrWhiteSpace(items[0].UnavailableReason));
        Assert.True(items[1].Available);

        // The greyed one is stepped over, and the reason is given when nothing else can be undone.
        var result = await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.True(result.Done);
        Assert.Equal("Move title", result.Description);
        Assert.Equal(["undo Move title"], log);
        Assert.Single(history.UndoItems);
    }

    [Fact]
    public async Task Undo_says_why_when_everything_left_is_greyed()
    {
        using var history = Create();
        history.Record(new DelegateEntry("Move camera", "layout", _ => Task.CompletedTask) { UsesEngine = true });
        history.InvalidateEngineEntries();

        var result = await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.False(result.Done);
        Assert.False(string.IsNullOrWhiteSpace(result.Blocked));
        Assert.Single(history.UndoItems);
    }

    [Fact]
    public async Task Undo_up_to_here_undoes_that_entry_and_everything_after_it()
    {
        using var history = Create();
        var log = new List<string>();
        history.Record(Entry("a", "widgets", log));
        history.Record(Entry("b", "layout", log));
        history.Record(Entry("c", "widgets", log));

        var result = await history.UndoUpToAsync(history.UndoItems[1].Id, TestContext.Current.CancellationToken);
        Assert.True(result.Done);
        Assert.Equal(["undo c", "undo b"], log);
        Assert.Equal("a", Assert.Single(history.UndoItems).Description);
    }

    [Fact]
    public void Files_an_entry_refers_to_are_released_only_when_it_leaves_the_history()
    {
        using var history = Create();
        const string file = "0123456789abcdef0123456789abcdef.mp3";
        var released = new List<string>();
        history.FilesReleased += (_, e) => released.AddRange(e.Files);
        history.Record(new DelegateEntry("Deleted a sound", "soundboard", _ => Task.CompletedTask, files: [file]));

        Assert.True(history.IsFileReferenced(file));
        Assert.Empty(released);

        history.RemoveWhere(_ => true);
        Assert.False(history.IsFileReferenced(file));
        Assert.Equal([file], released);
    }

    [Fact]
    public async Task Redo_keeps_files_referenced_too()
    {
        using var history = Create();
        const string file = "0123456789abcdef0123456789abcdef.mp3";
        history.Record(new DelegateEntry("Replaced a sound", "soundboard", _ => Task.CompletedTask, _ => Task.CompletedTask, [file]));
        await history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.True(history.IsFileReferenced(file));
    }

    private sealed class CountingEntry : HistoryEntry
    {
        private readonly List<int> _steps;
        private int _amount;

        public CountingEntry(string description, string key, int amount, List<int> steps)
            : base(description, "layout")
        {
            _steps = steps;
            _amount = amount;
            MergeKey = key;
        }

        public override Task<HistoryStep> UndoAsync(CancellationToken cancellationToken)
        {
            _steps.Add(_amount);
            return Task.FromResult(HistoryStep.Done);
        }

        public override Task<HistoryStep> RedoAsync(CancellationToken cancellationToken) => Task.FromResult(HistoryStep.Done);

        public override EntryMerge TryMerge(HistoryEntry newer)
        {
            if (newer is not CountingEntry other || other.MergeKey != MergeKey || MergeKey is null) return EntryMerge.No;
            _amount += other._amount;
            return _amount == 0 ? EntryMerge.Cancelled : EntryMerge.Merged;
        }
    }
}
