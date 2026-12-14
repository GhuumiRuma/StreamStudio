using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class OcclusionMapTests
{
    private const int Pixels = OcclusionMap.ModelSize * OcclusionMap.ModelSize;
    private const int Face = 3;
    private const int BodySkin = 2;

    // The model's answer for a picture that is all one thing, sure of it.
    private static float[] All(int kind)
    {
        var logits = new float[Pixels * OcclusionMap.Classes];
        for (var p = 0; p < Pixels; p++)
            logits[p * OcclusionMap.Classes + kind] = 8f;
        return logits;
    }

    private static byte[] Run(float[] logits, float[]? held = null)
    {
        var map = new byte[OcclusionMap.Size * OcclusionMap.Size];
        OcclusionMap.Update(logits, held ?? new float[OcclusionMap.Size * OcclusionMap.Size], map);
        return map;
    }

    [Fact]
    public void A_face_is_not_in_front_of_anything_but_a_hand_is()
    {
        Assert.All(Run(All(Face)), b => Assert.Equal(0, b));

        // Quick to cover: one answer takes a cell most of the way, and a second nearly all the way.
        var held = new float[OcclusionMap.Size * OcclusionMap.Size];
        var first = Run(All(BodySkin), held)[0];
        var second = Run(All(BodySkin), held)[0];
        Assert.InRange(first, 200, 210);
        Assert.True(second > first && second >= 240);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Background_and_hair_are_not_in_front_of_the_face(int kind)
    {
        Assert.All(Run(All(kind)), b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void Clothes_and_other_things_are_in_front_of_the_face(int kind)
    {
        var held = new float[OcclusionMap.Size * OcclusionMap.Size];
        Run(All(kind), held);
        Assert.All(Run(All(kind), held), b => Assert.True(b >= 240));
    }

    [Fact]
    public void A_cell_the_model_is_unsure_of_is_left_alone()
    {
        var logits = All(Face);
        for (var p = 0; p < Pixels; p++)
            logits[p * OcclusionMap.Classes + BodySkin] = 8f - 0.5f;

        // About 40 percent of the chance goes to skin that isn't the face: doubtful, so nothing is hidden.
        Assert.All(Run(logits), b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_hand_that_goes_away_fades_more_slowly_than_it_came()
    {
        var held = new float[OcclusionMap.Size * OcclusionMap.Size];
        Run(All(BodySkin), held);
        Run(All(BodySkin), held);
        var gone = Run(All(Face), held)[0];
        Assert.InRange(gone, 80, 160);
    }

    [Fact]
    public void Only_the_cells_over_the_hand_are_covered()
    {
        var logits = All(Face);
        for (var y = 0; y < OcclusionMap.ModelSize; y++)
        {
            for (var x = OcclusionMap.ModelSize / 2; x < OcclusionMap.ModelSize; x++)
            {
                var at = (y * OcclusionMap.ModelSize + x) * OcclusionMap.Classes;
                logits[at + Face] = 0f;
                logits[at + BodySkin] = 8f;
            }
        }

        var held = new float[OcclusionMap.Size * OcclusionMap.Size];
        Run(logits, held);
        var map = Run(logits, held);
        Assert.Equal(0, map[10 * OcclusionMap.Size + 10]);
        Assert.True(map[10 * OcclusionMap.Size + 100] >= 240);
    }

    [Fact]
    public void The_model_is_fed_the_whole_picture_as_red_green_blue_from_0_to_1()
    {
        var image = new TapImage(8, 4);
        image.Begin(8, 4);
        for (var i = 0; i < 8 * 4; i++)
        {
            image.Pixels[i * 4] = 255;
            image.Pixels[i * 4 + 1] = 0;
            image.Pixels[i * 4 + 2] = 51;
            image.Pixels[i * 4 + 3] = 255;
        }

        var input = new float[Pixels * 3];
        OcclusionMap.FillInput(image, input);
        Assert.Equal(1f, input[0], 3);
        Assert.Equal(0f, input[1], 3);
        Assert.Equal(0.2f, input[2], 3);
        Assert.Equal(1f, input[^3], 3);
        Assert.Equal(0.2f, input[^1], 3);
    }

    [Fact]
    public void A_picture_that_is_bright_on_the_right_is_bright_on_the_right_in_the_input()
    {
        var image = new TapImage(64, 64);
        image.Begin(64, 64);
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var o = (y * 64 + x) * 4;
                image.Pixels[o] = image.Pixels[o + 1] = image.Pixels[o + 2] = (byte)(x < 32 ? 0 : 255);
                image.Pixels[o + 3] = 255;
            }
        }

        var input = new float[Pixels * 3];
        OcclusionMap.FillInput(image, input);
        var row = 100 * OcclusionMap.ModelSize;
        Assert.Equal(0f, input[(row + 10) * 3], 2);
        Assert.Equal(1f, input[(row + 245) * 3], 2);
    }
}

public sealed class OcclusionHandoffTests
{
    [Fact]
    public void A_picture_is_taken_once_and_only_when_it_is_new()
    {
        var handoff = new OcclusionHandoff();
        var into = new byte[OcclusionMap.Size * OcclusionMap.Size];
        var seen = 0;
        Assert.False(handoff.Take(ref seen, into, out _));

        var map = new byte[OcclusionMap.Size * OcclusionMap.Size];
        map[5] = 200;
        handoff.Publish(map, 12.5);
        Assert.True(handoff.Take(ref seen, into, out var at));
        Assert.Equal(200, into[5]);
        Assert.Equal(12.5, at);
        Assert.False(handoff.Take(ref seen, into, out _));
    }
}

public sealed class OcclusionWorkerTests
{
    private sealed class Fake : ISegmenter
    {
        public int Runs;
        public int Started;
        public volatile int Kind = 2;
        public readonly ManualResetEventSlim Go = new(true);

        public void Run(float[] input, float[] logits)
        {
            Interlocked.Increment(ref Started);
            Go.Wait();
            Array.Clear(logits);
            for (var p = 0; p < logits.Length / OcclusionMap.Classes; p++)
                logits[p * OcclusionMap.Classes + Kind] = 8f;
            Interlocked.Increment(ref Runs);
        }
    }

    private static TapImage Picture()
    {
        var image = new TapImage(16, 16);
        image.Begin(16, 16);
        return image;
    }

    // Waits for done to be true, but at most the given seconds.
    private static void WaitUntil(Func<bool> done, double seconds = 5)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until)
            Thread.Sleep(5);
    }

    [Fact]
    public void It_looks_when_offered_and_not_again_until_enough_time_has_passed()
    {
        var fake = new Fake();
        using var worker = new OcclusionWorker(() => fake);
        var image = Picture();
        var seen = 0;
        var into = new byte[OcclusionMap.Size * OcclusionMap.Size];

        worker.Offer(image, 100);
        WaitUntil(() => worker.Handoff.Take(ref seen, into, out _));
        Assert.Equal(1, fake.Runs);
        WaitUntil(() => false, 0.05);

        worker.Offer(image, 100 + OcclusionWorker.Every / 2);
        WaitUntil(() => false, 0.1);
        Assert.Equal(1, fake.Runs);

        worker.Offer(image, 100 + OcclusionWorker.Every * 2);
        WaitUntil(() => worker.Handoff.Take(ref seen, into, out _));
        Assert.Equal(2, fake.Runs);
        Assert.True(into[0] > 0);
    }

    [Fact]
    public void Without_a_model_it_gives_up_quietly()
    {
        using var worker = new OcclusionWorker(() => null);
        worker.Offer(Picture(), 1);
        WaitUntil(() => worker.Failed);
        Assert.True(worker.Failed);
    }

    [Fact]
    public void After_the_faces_are_lost_a_hand_that_has_gone_leaves_nothing_behind()
    {
        var fake = new Fake();
        using var worker = new OcclusionWorker(() => fake);
        var image = Picture();
        var seen = 0;
        var into = new byte[OcclusionMap.Size * OcclusionMap.Size];

        worker.Offer(image, 100);
        WaitUntil(() => worker.Handoff.Take(ref seen, into, out _));
        Assert.True(into[0] > 0);

        worker.Reset();
        fake.Kind = 3;
        OfferUntilStarted(worker, fake, image, 2);
        WaitUntil(() => worker.Handoff.Take(ref seen, into, out _));
        Assert.Equal(2, fake.Runs);
        Assert.All(into, b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_look_still_running_when_the_faces_are_lost_is_thrown_away()
    {
        var fake = new Fake();
        fake.Go.Reset();
        using var worker = new OcclusionWorker(() => fake);
        var image = Picture();
        var seen = 0;
        var into = new byte[OcclusionMap.Size * OcclusionMap.Size];

        worker.Offer(image, 100);
        WaitUntil(() => fake.Started == 1);
        worker.Reset();
        fake.Go.Set();
        WaitUntil(() => fake.Runs == 1);
        WaitUntil(() => false, 0.05);
        Assert.False(worker.Handoff.Take(ref seen, into, out _));

        OfferUntilStarted(worker, fake, image, 2);
        WaitUntil(() => worker.Handoff.Take(ref seen, into, out _));
        Assert.Equal(2, fake.Runs);
    }

    // Offers the picture (each time a little later) until the model has started that many looks, and no more: offering
    // while waiting for the answer could start yet another look as soon as the worker is free.
    private static void OfferUntilStarted(OcclusionWorker worker, Fake fake, TapImage image, int looks)
    {
        var at = 1000d;
        WaitUntil(() =>
        {
            if (Volatile.Read(ref fake.Started) < looks)
                worker.Offer(image, at += 1);
            return Volatile.Read(ref fake.Started) >= looks;
        });
    }
}
