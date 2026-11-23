using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class FaceHandoffTests
{
    private static FaceFrame Frame(double at) => new(at, 1920, 1080, 960, 540, 1, MaskPlanes.Lips, []);

    [Fact]
    public void Nothing_is_new_before_the_first_look_and_the_frame_is_the_empty_one()
    {
        var handoff = new FaceHandoff();
        var seen = 0;
        var reading = new MaskAtlas();
        var mine = reading;

        Assert.False(handoff.Take(ref seen, ref reading, out var frame));

        Assert.Same(FaceFrame.Empty, frame);
        Assert.Same(mine, reading);
    }

    [Fact]
    public void A_finished_look_is_taken_once_together_with_the_pictures_it_was_drawn_in()
    {
        var handoff = new FaceHandoff();
        var written = new MaskAtlas();
        var frame = Frame(1);
        var seen = 0;
        var reading = new MaskAtlas();

        var spare = handoff.Publish(frame, written);

        Assert.NotSame(written, spare);
        Assert.NotSame(reading, spare);
        Assert.True(handoff.Take(ref seen, ref reading, out var got));
        Assert.Same(frame, got);
        Assert.Same(written, reading);

        Assert.False(handoff.Take(ref seen, ref reading, out var again));
        Assert.Same(frame, again);
        Assert.Same(written, reading);
    }

    [Fact]
    public void When_looks_pile_up_unread_the_newest_is_taken_with_its_own_pictures()
    {
        var handoff = new FaceHandoff();
        var first = new MaskAtlas();
        var second = new MaskAtlas();
        var seen = 0;
        var reading = new MaskAtlas();

        var spare = handoff.Publish(Frame(1), first);
        handoff.Publish(Frame(2), spare);
        var newest = Frame(3);
        handoff.Publish(newest, second);

        Assert.True(handoff.Take(ref seen, ref reading, out var got));
        Assert.Same(newest, got);
        Assert.Same(second, reading);
    }

    [Fact]
    public void Each_of_the_three_sets_of_pictures_has_one_holder_however_the_two_threads_interleave()
    {
        var handoff = new FaceHandoff();
        var writing = new MaskAtlas();
        var reading = new MaskAtlas();
        var seen = 0;
        var every = new HashSet<MaskAtlas>(ReferenceEqualityComparer.Instance) { writing, reading };
        var random = new Random(11);

        for (var round = 0; round < 500; round++)
        {
            if (random.Next(3) < 2)
            {
                var published = writing;
                writing = handoff.Publish(Frame(round), published);
                every.Add(writing);
                Assert.NotSame(published, writing);
            }
            else
            {
                handoff.Take(ref seen, ref reading, out _);
            }

            Assert.NotSame(writing, reading);
        }

        Assert.Equal(3, every.Count);
    }

    [Fact(Timeout = 60000)]
    public async Task A_set_of_pictures_that_is_being_read_is_never_drawn_into()
    {
        const int Looks = 20000;
        var cancel = TestContext.Current.CancellationToken;
        var handoff = new FaceHandoff();
        var torn = 0;

        // The writer stamps every set with the number of the look, and says the same in the frame. A reader that finds
        // a stamp that isn't the number of the look it was given has been handed a set somebody else was drawing in.
        var writer = Task.Run(() =>
        {
            var writing = new MaskAtlas();
            for (var look = 1; look <= Looks && !cancel.IsCancellationRequested; look++)
            {
                var stamp = writing.Picture(0);
                for (var at = 0; at < 64; at++)
                {
                    stamp[at] = (byte)look;
                }

                writing = handoff.Publish(Frame(look), writing);
            }
        }, cancel);

        var reader = Task.Run(() =>
        {
            var reading = new MaskAtlas();
            var seen = 0;
            var last = 0;
            while (last < Looks && !cancel.IsCancellationRequested)
            {
                if (!handoff.Take(ref seen, ref reading, out var frame))
                {
                    Thread.Yield();
                    continue;
                }

                last = (int)frame.CapturedAt;
                var stamp = reading.Picture(0);
                for (var pass = 0; pass < 8; pass++)
                {
                    for (var at = 0; at < 64; at++)
                    {
                        if (stamp[at] != (byte)last)
                        {
                            Interlocked.Increment(ref torn);
                        }
                    }
                }
            }
        });

        await Task.WhenAll(writer, reader);

        Assert.Equal(0, torn);
    }
}
