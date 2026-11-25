namespace StreamStudio.Overlay.Tests;

public sealed class PreviewAudioQueueTests
{
    private readonly List<string> _played = [];

    private PreviewAudioQueue Queue() => new(message =>
    {
        _played.Add(message);
        return ValueTask.CompletedTask;
    });

    [Fact]
    public async Task A_message_before_the_player_is_ready_plays_once_it_is_and_in_order()
    {
        var queue = Queue();
        await queue.HandleAsync("play-1");
        await queue.HandleAsync("stopSounds");
        await queue.HandleAsync("play-2");
        Assert.Empty(_played);

        await queue.ReadyAsync();

        Assert.Equal(["play-1", "stopSounds", "play-2"], _played);
    }

    [Fact]
    public async Task Messages_after_it_is_ready_play_straight_away()
    {
        var queue = Queue();
        await queue.ReadyAsync();

        await queue.HandleAsync("play-1");

        Assert.Equal(["play-1"], _played);
    }

    [Fact]
    public async Task A_message_that_arrives_while_the_queue_plays_waits_its_turn()
    {
        PreviewAudioQueue? queue = null;
        var late = false;
        queue = new PreviewAudioQueue(async message =>
        {
            _played.Add(message);
            if (message == "first" && !late)
            {
                late = true;
                await queue!.HandleAsync("late");
            }
        });
        await queue.HandleAsync("first");
        await queue.HandleAsync("second");

        await queue.ReadyAsync();
        await queue.HandleAsync("after");

        Assert.Equal(["first", "second", "late", "after"], _played);
    }

    [Fact]
    public async Task After_a_failed_load_nothing_is_kept_or_played()
    {
        var queue = Queue();
        await queue.HandleAsync("play-1");

        queue.Close();
        await queue.ReadyAsync();
        await queue.HandleAsync("play-2");

        Assert.Empty(_played);
    }

    [Fact]
    public async Task A_queued_message_that_fails_is_skipped_and_the_rest_still_play()
    {
        var failures = new List<Exception>();
        var queue = new PreviewAudioQueue(message =>
        {
            if (message == "play-1") throw new InvalidOperationException("The page said no.");
            _played.Add(message);
            return ValueTask.CompletedTask;
        }, failures.Add);
        await queue.HandleAsync("play-1");
        await queue.HandleAsync("play-2");

        await queue.ReadyAsync();
        await queue.HandleAsync("play-3");

        Assert.Equal(["play-2", "play-3"], _played);
        Assert.Single(failures);
    }

    [Fact]
    public async Task The_queue_stops_quietly_when_the_page_is_gone()
    {
        var failures = new List<Exception>();
        var queue = new PreviewAudioQueue(_ => throw new Microsoft.JSInterop.JSDisconnectedException("gone"), failures.Add);
        await queue.HandleAsync("play-1");
        await queue.HandleAsync("play-2");

        await queue.ReadyAsync();
        await queue.HandleAsync("play-3");

        Assert.Empty(failures);
        Assert.Empty(_played);
    }
}
