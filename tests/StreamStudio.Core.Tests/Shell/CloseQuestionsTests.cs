using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class CloseQuestionsTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private int _boxes;
    private CloseButtonAnswer _boxAnswer = CloseButtonAnswer.KeepInTray;

    private CloseQuestions Create() => new(
        (_, _) =>
        {
            Interlocked.Increment(ref _boxes);
            return new CloseQuestionResult(_boxAnswer, Remember: false);
        },
        _time);

    [Fact]
    public async Task A_question_that_never_reaches_the_screen_is_asked_with_the_message_box_after_two_seconds()
    {
        var questions = Create();
        using var host = questions.AttachHost();

        var task = questions.AskAsync(CloseButtonStep.AskLive, "You're live.");
        _time.Advance(TimeSpan.FromSeconds(1.9));
        Assert.False(task.IsCompleted);

        _time.Advance(TimeSpan.FromSeconds(0.2));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(CloseButtonAnswer.KeepInTray, result.Answer);
        Assert.Equal(1, _boxes);
        Assert.False(questions.IsAsking);
        Assert.Null(questions.Current);
    }

    [Fact]
    public async Task The_pages_question_is_taken_away_before_the_message_box_opens()
    {
        var seenByBox = new TaskCompletionSource<bool>();
        CloseQuestions? questions = null;
        questions = new CloseQuestions((_, _) =>
        {
            seenByBox.TrySetResult(questions!.Current is null);
            return new CloseQuestionResult(CloseButtonAnswer.Cancel, Remember: false);
        }, _time);
        using var host = questions.AttachHost();
        var changes = 0;
        questions.Changed += (_, _) => Interlocked.Increment(ref changes);

        var task = questions.AskAsync(CloseButtonStep.AskLive, "You're live.");
        var afterAsk = changes;
        _time.Advance(CloseQuestions.ShowDeadline + TimeSpan.FromMilliseconds(1));
        await task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(await seenByBox.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(changes > afterAsk);
    }

    [Fact]
    public async Task A_question_that_is_on_screen_is_left_alone_and_the_X_works_again_after_she_answers()
    {
        var questions = Create();
        using var host = questions.AttachHost();

        var task = questions.AskAsync(CloseButtonStep.AskLive, "You're live.");
        questions.MarkShown(questions.Current!);
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.False(task.IsCompleted);
        Assert.Equal(0, _boxes);

        questions.Answer(CloseButtonAnswer.Cancel, remember: false);
        Assert.Equal(CloseButtonAnswer.Cancel, (await task).Answer);
        Assert.False(questions.IsAsking);
    }

    [Fact]
    public async Task Pressing_the_X_again_shows_the_question_again_with_a_fresh_two_seconds()
    {
        var questions = Create();
        using var host = questions.AttachHost();
        var changes = 0;
        questions.Changed += (_, _) => changes++;

        var task = questions.AskAsync(CloseButtonStep.AskLive, "You're live.");
        _time.Advance(TimeSpan.FromSeconds(1.5));
        var afterAsk = changes;

        questions.AskAgain();
        Assert.Equal(afterAsk + 1, changes);

        _time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.False(task.IsCompleted);

        questions.MarkShown(questions.Current!);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(task.IsCompleted);
        Assert.Equal(0, _boxes);

        // Pressed again after it was on screen and then lost: it has to reach the screen again.
        questions.AskAgain();
        _time.Advance(TimeSpan.FromSeconds(2.1));
        Assert.Equal(CloseButtonAnswer.KeepInTray, (await task.WaitAsync(TimeSpan.FromSeconds(10))).Answer);
        Assert.Equal(1, _boxes);
    }

    [Fact]
    public void Asking_again_with_nothing_open_does_nothing()
    {
        var questions = Create();
        var changes = 0;
        questions.Changed += (_, _) => changes++;

        questions.AskAgain();

        Assert.Equal(0, changes);
        Assert.False(questions.IsAsking);
    }

    [Fact]
    public async Task Without_the_window_s_question_the_message_box_asks_straight_away()
    {
        var questions = Create();

        var result = await questions.AskAsync(CloseButtonStep.AskQuitOrTray);

        Assert.Equal(CloseButtonAnswer.KeepInTray, result.Answer);
        Assert.Equal(1, _boxes);
    }
}
