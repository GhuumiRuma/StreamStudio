namespace StreamStudio.Overlay.Tests;

/// <summary>
/// The in-app listeners of the overlay feed: the previews and the preview's sound player. Each hears its own feed from
/// the moment it subscribes until it lets go or keeps failing.
/// </summary>
public sealed class OverlayFeedTests
{
    [Fact]
    public void Each_listener_hears_its_own_feed_until_it_lets_go()
    {
        using var fx = new OverlayFixture();
        var previews = new[] { new List<string>(), new List<string>() };
        var players = new[] { new List<string>(), new List<string>() };
        var leaving = fx.Feed.SubscribePreview(Into(previews[0]));
        using var staying = fx.Feed.SubscribePreview(Into(previews[1]));
        var leavingPlayer = fx.Feed.SubscribePreviewAudio(Into(players[0]));
        using var stayingPlayer = fx.Feed.SubscribePreviewAudio(Into(players[1]));

        // A preview hears the state the moment it subscribes; the sound player doesn't.
        Assert.All(previews, heard => Assert.Single(heard, m => m.Contains("\"type\":\"state\"", StringComparison.Ordinal)));
        Assert.All(players, heard => Assert.Empty(heard));

        fx.Events.StopAllSounds();
        leaving.Dispose();
        leaving.Dispose();
        leavingPlayer.Dispose();
        fx.Events.StopAllSounds();

        Assert.Equal([1, 2, 1, 2], previews.Concat(players).Select(heard => heard.Count(m => m.Contains("stopSounds", StringComparison.Ordinal))));
    }

    [Fact]
    public void A_preview_that_keeps_failing_is_dropped_and_the_others_still_hear()
    {
        using var fx = new OverlayFixture();
        var calls = 0;
        var heard = new List<string>();
        using var failing = fx.Feed.SubscribePreview(_ =>
        {
            calls++;
            throw new InvalidOperationException("The page went away.");
        });
        using var working = fx.Feed.SubscribePreview(Into(heard));

        for (var i = 0; i < 8; i++)
        {
            fx.Events.StopAllSounds();
        }

        Assert.Equal(5, calls);
        Assert.Equal(8, heard.Count(m => m.Contains("stopSounds", StringComparison.Ordinal)));
    }

    private static Func<string, ValueTask> Into(List<string> heard) => message =>
    {
        lock (heard)
        {
            heard.Add(message);
        }

        return ValueTask.CompletedTask;
    };
}
