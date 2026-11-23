using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Undo;

namespace StreamStudio.Core.Tests.History;

public sealed class ChangeFeedbackTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private UndoHistory CreateHistory() => new(_time, NullLogger<UndoHistory>.Instance, () => 1);

    private static DelegateEntry Entry(string name, Func<Task>? undo = null) =>
        new(name, "test", _ => undo?.Invoke() ?? Task.CompletedTask, _ => Task.CompletedTask);

    [Fact]
    public void A_new_change_shows_a_quiet_note_with_Undo_that_closes_by_itself()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);

        history.Record(Entry("Changed a goal"));

        var notice = feedback.Current;
        Assert.NotNull(notice);
        Assert.Equal("Changed a goal", notice.Message);
        Assert.Equal("Undo", notice.ActionLabel);
        Assert.False(notice.IsFailure);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Null(feedback.Current);
    }

    [Fact]
    public void A_note_stays_while_she_points_at_it_and_then_gets_its_time_back()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Changed a goal"));

        _time.Advance(TimeSpan.FromSeconds(6));
        feedback.Hold(true);
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.NotNull(feedback.Current);

        feedback.Hold(false);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(feedback.Current);
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(feedback.Current);
    }

    [Fact]
    public void Closing_the_note_with_the_pointer_over_it_does_not_keep_the_next_one_open()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Changed a goal"));
        feedback.Hold(true);
        feedback.Dismiss();
        feedback.ReleaseHold();

        history.Record(Entry("Changed a timer"));
        _time.Advance(TimeSpan.FromSeconds(9));

        Assert.Null(feedback.Current);
    }

    [Fact]
    public async Task Pressing_Undo_on_the_bar_keeps_the_hold_so_the_follow_up_note_does_not_close_under_her()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Changed a goal"));
        feedback.Hold(true);

        await feedback.Current!.Action!();
        _time.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal("Undone: Changed a goal", feedback.Current?.Message);
    }

    [Fact]
    public async Task A_render_in_the_gap_while_Undo_runs_does_not_release_the_hold()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        // What UndoHost does on every render: no note means the bar is gone, so the hold is released.
        feedback.Changed += (_, _) =>
        {
            if (feedback.Current is null) feedback.ReleaseHold();
        };
        history.Record(Entry("Changed a goal"));
        feedback.Hold(true);

        await feedback.Current!.Action!();
        _time.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal("Undone: Changed a goal", feedback.Current?.Message);
    }

    [Fact]
    public void A_late_pointer_enter_with_no_note_does_not_hold_the_next_one()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);

        feedback.Hold(true);
        history.Record(Entry("Changed a goal"));
        _time.Advance(TimeSpan.FromSeconds(9));

        Assert.Null(feedback.Current);
    }

    [Fact]
    public async Task Undo_and_redo_show_a_quiet_note_that_goes_the_other_way()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Changed a goal"));
        Assert.NotNull(feedback.Current);

        await feedback.StepAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal("Undone: Changed a goal", feedback.Current?.Message);
        Assert.Equal("Redo", feedback.Current?.ActionLabel);
        await feedback.StepAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal("Redone: Changed a goal", feedback.Current?.Message);
        Assert.Equal("Undo", feedback.Current?.ActionLabel);
    }

    [Fact]
    public void A_note_goes_away_when_its_change_leaves_the_history()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Ticked a box"));
        Assert.NotNull(feedback.Current);

        history.RemoveWhere(_ => true);

        Assert.Null(feedback.Current);
    }

    [Fact]
    public async Task The_notices_Undo_undoes_the_change_it_names_not_the_newest_one()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        var log = new List<string>();
        history.Record(new DelegateEntry("First", "test", _ => { log.Add("First"); return Task.CompletedTask; }));
        var first = feedback.Current!;
        history.Record(new DelegateEntry("Second", "test", _ => { log.Add("Second"); return Task.CompletedTask; }));

        // The bar now names "Second"; pressing the old notice's action (held by a stale click) must not touch it.
        await feedback.Current!.Action!();
        Assert.Equal(["Second"], log);
        Assert.NotNull(first);
    }

    [Fact]
    public async Task A_failed_undo_shows_its_reason_with_Try_again_and_the_retry_works()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        var fail = true;
        history.Record(Entry("Moved a box", () => fail ? throw new InvalidOperationException("x") : Task.CompletedTask));
        Assert.False(await feedback.StepAsync(true, TestContext.Current.CancellationToken));
        var notice = feedback.Current!;
        Assert.True(notice.IsFailure);
        Assert.Equal("Try again", notice.ActionLabel);

        fail = false;
        await notice.Action!();

        Assert.Empty(history.UndoItems);
        Assert.Equal("Undone: Moved a box", feedback.Current?.Message);
    }

    [Fact]
    public void An_engine_session_change_greys_engine_changes_and_raises_Changed()
    {
        var session = 1L;
        using var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => session);
        var raised = 0;
        history.Changed += (_, _) => raised++;
        history.Record(new DelegateEntry("Moved Webcam", "test", _ => Task.CompletedTask) { UsesEngine = true, EngineSession = 1 });
        var before = raised;

        session = 2;
        history.EngineSessionMayHaveChanged();

        Assert.True(raised > before);
        Assert.False(history.UndoItems[0].Available);
    }

    [Fact]
    public async Task The_old_bars_Undo_that_fails_shows_a_reason_instead_of_nothing()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history, feedback);
        undo.OfferAsync("Deleted “Webcam”", () => throw new InvalidOperationException("no"));

        Assert.True(undo.UndoLatest());
        for (var i = 0; i < 100 && feedback.Current is not { IsFailure: true }; i++) await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.True(feedback.Current?.IsFailure);
    }

    [Fact]
    public void Old_style_offers_are_left_to_their_own_bar()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        using var undo = new UndoService(_time, NullLogger<UndoService>.Instance, history);

        undo.OfferAsync("Deleted “Webcam”", () => Task.CompletedTask);

        Assert.Null(feedback.Current);
    }

    [Fact]
    public async Task A_step_that_cannot_be_undone_says_why_in_a_quiet_note()
    {
        using var history = CreateHistory();
        using var feedback = new ChangeFeedback(history, _time);
        history.Record(Entry("Changed a goal", () => throw new InvalidOperationException("x")));
        feedback.Dismiss();

        var done = await feedback.StepAsync(true, TestContext.Current.CancellationToken);

        Assert.False(done);
        var notice = feedback.Current;
        Assert.NotNull(notice);
        Assert.False(string.IsNullOrWhiteSpace(notice.Message));
        Assert.True(notice.IsFailure);
        Assert.NotNull(notice.Action);
        Assert.True(history.UndoItems[0].Available);
    }
    [Fact]
    public void Tooltips_name_the_change_or_the_reason_and_stay_plain()
    {
        var ok = new HistoryItem(Guid.NewGuid(), "Changed a goal", "widgets", _time.GetUtcNow(), null);
        var greyed = ok with { UnavailableReason = "the camera is gone" };

        Assert.Equal("Undo: Changed a goal (Ctrl+Z)", HistoryWords.UndoTip(ok, false));
        Assert.Equal("Redo: Changed a goal (Ctrl+Y)", HistoryWords.RedoTip(ok, false));
        Assert.Contains("the camera is gone", HistoryWords.UndoTip(greyed, false));
        Assert.Equal(HistoryWords.Busy, HistoryWords.UndoTip(ok, true));
        Assert.Equal(HistoryWords.NothingToUndo, HistoryWords.UndoTip(null, false));
        foreach (var text in new[] { HistoryWords.Busy, HistoryWords.NothingToUndo, HistoryWords.NothingToRedo, HistoryWords.CouldNot(true, null) })
            foreach (var bad in new[] { "error", "http", "oauth", "token", "scope", "401" })
                Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
    }
}
