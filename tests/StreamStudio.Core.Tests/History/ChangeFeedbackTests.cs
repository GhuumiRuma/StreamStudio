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
