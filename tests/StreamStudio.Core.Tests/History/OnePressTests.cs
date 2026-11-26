using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.Tests.History;

/// <summary>One press undoes only the change it names: already-back changes, "Undo up to here" and Try again.</summary>
public sealed class OnePressTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private UndoHistory CreateHistory() => new(_time, NullLogger<UndoHistory>.Instance, () => 1);

    private sealed class ScriptedEntry(string name, Func<HistoryStep> undo) : HistoryEntry(name, "test")
    {
        public int Runs { get; private set; }

        public override Task<HistoryStep> UndoAsync(CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(undo());
        }

        public override Task<HistoryStep> RedoAsync(CancellationToken cancellationToken) => Task.FromResult(HistoryStep.Done);
    }

    [Fact]
    public async Task A_change_that_was_already_back_ends_the_press_and_undoes_nothing_older()
    {
        using var history = CreateHistory();
        var older = new ScriptedEntry("Older", () => HistoryStep.Done);
        var newer = new ScriptedEntry("Newer", () => HistoryStep.Already);
        history.Record(older);
        history.Record(newer);

        var result = await history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.True(result.AlreadyDone);
        Assert.False(result.Done);
        Assert.Equal(0, older.Runs);
        Assert.Equal("Older", history.NextUndo?.Description);
    }

    [Fact]
    public async Task Undo_up_to_here_only_touches_the_target_and_what_is_newer()
    {
        using var history = CreateHistory();
        var oldest = new ScriptedEntry("Oldest", () => HistoryStep.Done);
        var target = new ScriptedEntry("Target", () => HistoryStep.Already);
        var newest = new ScriptedEntry("Newest", () => HistoryStep.Done);
        history.Record(oldest);
        history.Record(target);
        history.Record(newest);

        var result = await history.UndoUpToAsync(target.Id, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Count);
        Assert.Equal(0, oldest.Runs);
        Assert.Equal(1, newest.Runs);
    }

    [Fact]
    public async Task Undo_up_to_here_says_where_and_why_it_stopped()
    {
        using var history = CreateHistory();
        var target = new ScriptedEntry("Target", () => HistoryStep.Done);
        var stuck = new ScriptedEntry("Middle", () => HistoryStep.Cannot("It was removed."));
        var newest = new ScriptedEntry("Newest", () => HistoryStep.Done);
        history.Record(target);
        history.Record(stuck);
        history.Record(newest);

        var result = await history.UndoUpToAsync(target.Id, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Count);
        Assert.Equal("Middle", result.StoppedAt);
        Assert.Equal("It was removed.", result.Blocked);
        Assert.Equal(0, target.Runs);
        Assert.Contains("Stopped at “Middle”: It was removed.", HistoryWords.StoppedAt(result.StoppedAt, result.Blocked, result.Count));
    }

    [Fact]
    public async Task Try_again_retries_the_same_change_not_a_different_one()
    {
        using var history = CreateHistory();
        var older = new ScriptedEntry("Older", () => HistoryStep.Done);
        var fails = true;
        var newer = new ScriptedEntry("Newer", () => fails ? throw new TimeoutException() : HistoryStep.Done);
        history.Record(older);
        history.Record(newer);
        using var feedback = new ChangeFeedback(history, _time);

        Assert.False(await feedback.StepAsync(true, TestContext.Current.CancellationToken));
        var notice = feedback.Current!;
        Assert.True(notice.IsFailure);
        Assert.Equal(newer.Id, notice.EntryId);

        // A newer change arrives before she presses Try again; the retry still goes to the failed one.
        fails = false;
        history.Record(new ScriptedEntry("Another", () => HistoryStep.Done));
        await notice.Action!();

        Assert.Equal(2, newer.Runs);
        Assert.Equal(0, older.Runs);
    }
}
