using System.Diagnostics;
using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The thread that finds the faces for one filter. It is a real thread, so these tests wait for it (for as long as it
/// takes, up to a generous limit) rather than guess how long a picture takes.
/// </summary>
public sealed class MakeupWorkerTests
{
    private const int Width = 960;
    private const int Height = 560;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static MakeupSettings Lips()
    {
        var look = new FaceLook();
        look.SetOn("lips", true);
        return new MakeupSettings(look, 0.5, 20);
    }

    private static bool WaitFor(Func<bool> done) => SpinWait.SpinUntil(done, Patience);

    // What the graphics thread does: write a picture, hand it in, and wait for it to be looked at.
    private static void Look(MakeupWorker worker, double at)
    {
        Hand(worker, at);
        Assert.True(WaitFor(() => !worker.Busy), "the picture was never looked at");
    }

    private static void Hand(MakeupWorker worker, double at)
    {
        Assert.False(worker.Busy, "the worker is still on the last picture");
        worker.Input.Begin(Width, Height);
        worker.Input.Pixels.AsSpan().Fill(0x90);
        worker.Submit(Lips(), at, Width * 2, Height * 2);
    }

    private static bool HasLips(MaskAtlas atlas)
    {
        var plane = BitOperations.TrailingZeroCount((uint)MaskPlanes.Lips);
        var bytes = atlas.Picture(plane >> 2);
        for (var at = plane & 3; at < bytes.Length; at += 4)
        {
            if (bytes[at] != 0)
            {
                return true;
            }
        }

        return false;
    }

    // What the graphics thread does with the answers.
    private sealed class Reader(MakeupWorker worker)
    {
        private int _seen;
        private MaskAtlas _atlas = new();

        public MaskAtlas Atlas => _atlas;

        public bool Take(out FaceFrame frame) => worker.Handoff.Take(ref _seen, ref _atlas, out frame);
    }

    // The pretend scene, except that the next thing it is asked to do can be made to go wrong.
    private sealed class Flaky(PretendScene scene) : IFaceDetector, IFaceLandmarker
    {
        private int _failNext;

        public void FailOnce() => Volatile.Write(ref _failNext, 1);

        public IReadOnlyList<FaceDetection> Detect(TapImage image)
        {
            Trip();
            return scene.Detect(image);
        }

        public float Landmarks(TapImage image, FaceRoi roi, Span<float> landmarks)
        {
            Trip();
            return scene.Landmarks(image, roi, landmarks);
        }

        private void Trip()
        {
            if (Interlocked.Exchange(ref _failNext, 0) != 0)
            {
                throw new InvalidOperationException("One picture goes wrong.");
            }
        }
    }

    [Fact]
    public void A_picture_handed_in_comes_back_as_a_look_with_the_face_in_it_and_the_worker_is_free_again()
    {
        var scene = new PretendScene();
        scene.Add(240f, 230f, 200f);
        using var worker = new MakeupWorker(() => new FaceAnalyser(scene, scene));
        var reader = new Reader(worker);
        Assert.False(reader.Take(out var nothing));
        Assert.Same(FaceFrame.Empty, nothing);

        Look(worker, 12.5);

        Assert.True(reader.Take(out var frame));
        var face = Assert.Single(frame.Faces);
        Assert.Equal(12.5, frame.CapturedAt);
        Assert.Equal(Width * 2, frame.SourceWidth);
        Assert.Equal(Height * 2, frame.SourceHeight);
        Assert.Equal(Width, frame.TapWidth);
        Assert.Equal(Height, frame.TapHeight);
        Assert.Equal(MaskNeeds.For("lips"), frame.Planes);
        Assert.True(face.Visible > 0.99f);
        Assert.True(HasLips(reader.Atlas), "the pictures that came with the look hold no lips");
        Assert.False(worker.Failed);

        // Nothing more is waiting.
        Assert.False(reader.Take(out _));
    }

    [Fact]
    public void The_same_face_keeps_its_number_from_one_picture_to_the_next()
    {
        var scene = new PretendScene();
        scene.Add(240f, 230f, 200f);
        using var worker = new MakeupWorker(() => new FaceAnalyser(scene, scene));
        var reader = new Reader(worker);

        Look(worker, 1);
        Assert.True(reader.Take(out var first));
        Look(worker, 1 + 1.0 / 24);
        Assert.True(reader.Take(out var second));
        Look(worker, 1 + 2.0 / 24);
        Assert.True(reader.Take(out var third));

        Assert.Equal(Assert.Single(first.Faces).Id, Assert.Single(second.Faces).Id);
        Assert.Equal(Assert.Single(first.Faces).Id, Assert.Single(third.Faces).Id);
        Assert.Equal(1 + 2.0 / 24, third.CapturedAt);
        Assert.True(HasLips(reader.Atlas));
    }

    [Fact]
    public void The_pictures_being_read_are_left_alone_while_the_next_looks_are_drawn()
    {
        var scene = new PretendScene();
        var person = scene.Add(240f, 230f, 200f);
        using var worker = new MakeupWorker(() => new FaceAnalyser(scene, scene));
        var reader = new Reader(worker);
        Look(worker, 1);
        Assert.True(reader.Take(out _));
        Assert.True(HasLips(reader.Atlas));
        var held = reader.Atlas.Picture(0).ToArray();

        // The face turns away, so the looks after it have nothing drawn, while the first is still being read.
        person.Yaw = 80f * MathF.PI / 180f;
        Look(worker, 1 + 1.0 / 24);
        Look(worker, 1 + 2.0 / 24);

        Assert.True(held.AsSpan().SequenceEqual(reader.Atlas.Picture(0)), "the pictures being read were drawn over");
        Assert.True(reader.Take(out var frame));
        Assert.Empty(frame.Faces);
        Assert.False(HasLips(reader.Atlas));
    }

    [Fact]
    public void When_there_are_no_models_the_worker_says_so_and_leaves_the_picture_alone()
    {
        using var worker = new MakeupWorker(() => null);
        var reader = new Reader(worker);
        Assert.False(worker.Failed);

        Hand(worker, 1);

        Assert.True(WaitFor(() => worker.Failed), "the worker never said it had no models");
        Assert.False(reader.Take(out var frame));
        Assert.Same(FaceFrame.Empty, frame);
    }

    [Fact]
    public void When_getting_the_models_ready_goes_wrong_the_worker_says_so_just_the_same()
    {
        using var worker = new MakeupWorker(() => throw new InvalidOperationException("The models are missing."));

        Hand(worker, 1);

        Assert.True(WaitFor(() => worker.Failed), "the worker never said it had no models");
    }

    [Fact]
    public void A_picture_that_goes_wrong_costs_only_that_picture_and_the_faces_are_found_again_from_scratch()
    {
        var scene = new PretendScene();
        scene.Add(240f, 230f, 200f);
        var flaky = new Flaky(scene);
        using var worker = new MakeupWorker(() => new FaceAnalyser(flaky, flaky));
        var reader = new Reader(worker);

        Look(worker, 1);
        Assert.True(reader.Take(out var first));
        var before = Assert.Single(first.Faces).Id;

        flaky.FailOnce();
        Look(worker, 1 + 1.0 / 24);

        // A failed look must take off the previous makeup, not leave it floating over an old position.
        Assert.True(reader.Take(out var cleared));
        Assert.Same(FaceFrame.Empty, cleared);
        Assert.False(HasLips(reader.Atlas));
        Assert.False(worker.Failed);

        Look(worker, 1 + 2.0 / 24);

        Assert.True(reader.Take(out var again));
        var face = Assert.Single(again.Faces);
        Assert.NotEqual(before, face.Id);
        Assert.Equal(1 + 2.0 / 24, again.CapturedAt);
        Assert.True(HasLips(reader.Atlas));
    }

    [Fact]
    public void Stopping_the_worker_is_quick_whether_it_is_waiting_or_has_never_been_used_and_can_be_done_twice()
    {
        var scene = new PretendScene();
        scene.Add(240f, 230f, 200f);
        // At normal priority: the real thread runs below normal, which a PC with every core busy may not schedule within the two seconds.
        var used = new MakeupWorker(() => new FaceAnalyser(scene, scene), ThreadPriority.Normal);
        Look(used, 1);
        var unused = new MakeupWorker(() => new FaceAnalyser(scene, scene), ThreadPriority.Normal);

        var timer = Stopwatch.StartNew();
        used.Dispose();
        used.Dispose();
        unused.Dispose();
        timer.Stop();

        // It waits up to two seconds for the thread; a thread that was told to stop needs nothing like that.
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1.5), $"stopping took {timer.Elapsed}");
    }

    [Fact]
    public void A_picture_handed_in_after_the_worker_has_stopped_is_dropped_and_the_worker_stays_free()
    {
        var scene = new PretendScene();
        scene.Add(240f, 230f, 200f);
        var worker = new MakeupWorker(() => new FaceAnalyser(scene, scene));
        var reader = new Reader(worker);
        Look(worker, 1);
        Assert.True(reader.Take(out var last));
        worker.Dispose();

        Hand(worker, 2);

        Assert.False(worker.Busy);
        Assert.False(worker.Failed);
        Assert.False(reader.Take(out var frame));
        Assert.Same(last, frame);
    }
}
