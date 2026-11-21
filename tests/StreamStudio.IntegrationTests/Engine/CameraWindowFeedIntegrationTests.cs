using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// The camera window with the real built-in engine, driven the way the app drives it: memory and a signal handed to the
/// engine through <see cref="EngineFrameFeedService"/>, and the pictures read back out of that memory. Her camera is
/// played by a plain color source that isn't in the live scene, so the window's picture can be checked pixel by pixel:
/// what it shows (see-through parts black, half see-through parts as over an empty scene), that closing the window lets
/// go of the camera, and that deleting her camera stops the window until a camera by that name is back (Undo, or another
/// source renamed to it), which the window then shows by itself. Nothing is streamed.
/// </summary>
public sealed class CameraWindowFeedIntegrationTests
{
    private const int CapacityWidth = 640;
    private const int CapacityHeight = 360;
    private const string CameraScene = "Camera only";
    private const string SpareScene = "Camera spare";
    private const string CameraName = "Cam";

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    private static readonly Rgb Red = new(255, 0, 0);
    private static readonly Rgb Green = new(0, 255, 0);
    private static readonly Rgb Blue = new(0, 0, 255);
    private static readonly Rgb Yellow = new(255, 255, 0);

    [Fact(Timeout = 300000)]
    public async Task WindowShowsHerCameraOutsideTheLiveSceneAndLetsGoOfItWhenClosed()
    {
        var obsZip = RequireEngine();
        var ct = TestContext.Current.CancellationToken;
        await GameCaptureE2ETests.WithEngineAsync(obsZip, async run =>
        {
            var controller = run.Controller;
            await PrepareAsync(run, backdrop: false, ct);
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = CameraScene }, ct);
            await CreateColorAsync(controller, CameraScene, CameraName, Red, 160, 90, enabled: true, ct);

            // Twice as wide, the new right half see-through, then all of it half see-through.
            await controller.RequestAsync("CreateSourceFilter", new JsonObject
            {
                ["sourceName"] = CameraName,
                ["filterName"] = "Pad",
                ["filterKind"] = "crop_filter",
                ["filterSettings"] = new JsonObject { ["relative"] = true, ["right"] = -160 },
            }, ct);
            await controller.RequestAsync("CreateSourceFilter", new JsonObject
            {
                ["sourceName"] = CameraName,
                ["filterName"] = "Fade",
                ["filterKind"] = "color_filter_v2",
                ["filterSettings"] = new JsonObject { ["opacity"] = 0.5 },
            }, ct);
            await FramesAsync(controller, 2, ct);
            Assert.False(await ShowingAsync(controller, CameraName, ct), "Her camera was shown before the camera window opened, so the test can't tell what the window does.");

            using var events = new FeedEvents(run.Supervisor.Current!.Channel);
            using var buffer = new FeedBuffer();
            using var feed = new EngineFrameFeedService(run.Supervisor, NullLogger<EngineFrameFeedService>.Instance);
            try
            {
                await OpenAsync(feed, buffer, FrameFeedChoice.Source(CameraName), ct);
                var alone = await FrameAsync(buffer, "The camera window didn't show her camera on its own", PaddedCamera(640, 180), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed her camera", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "Her camera didn't count as shown while only the camera window showed it", ct);

                // A smaller window gets a smaller picture of the same shape.
                feed.SetMaxSize(200, 200);
                await feed.Settled.WaitAsync(WaitLimit, ct);
                await FrameAsync(buffer, "The camera window's picture didn't shrink with the window", PaddedCamera(200, 56), ct);

                // Closing the window lets go of her camera and stops the pictures.
                await CloseAsync(feed, ct);
                Assert.Equal(FrameFeedStatus.Off, feed.Status);
                await UntilAsync(async () => !await ShowingAsync(controller, CameraName, ct), "Her camera still counted as shown after the camera window closed", ct);
                await NoNewFramesAsync(controller, buffer, "after the camera window closed", ct);
                Assert.False(run.EngineProcess.HasExited, "The engine stopped when the camera window closed.");

                // On its own, her camera should look as it would over an empty scene: the same camera, alone in the
                // live scene, in the whole picture.
                await controller.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = run.Scene, ["sourceName"] = CameraName, ["sceneItemEnabled"] = true }, ct);
                await OpenAsync(feed, buffer, FrameFeedChoice.Picture, ct);
                var live = await FrameAsync(buffer, "The camera window didn't show the whole picture", LiveCamera, ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed the whole picture", ct);
                var aloneRed = alone.In(0, 0, 0.5, 1).MidR;
                var liveRed = live.In(0, 0, 0.5, 0.5).MidR;
                run.Log(Invariant($"Half see-through red: {aloneRed} on its own, {liveRed} in the live scene."));
                Assert.True(Math.Abs(aloneRed - liveRed) <= 6, Invariant($"Her half see-through camera was red {aloneRed} on its own in the camera window but red {liveRed} in the live scene, where it's over an empty scene too."));

                await SettleAsync(controller, ct);
                AssertEvents(events);
            }
            finally
            {
                await CloseQuietlyAsync(feed);
            }
        }, ct, rootPrefix: "ss-camwin-feed-");
    }

    [Fact(Timeout = 300000)]
    public async Task RemovingHerCameraFromItsLastSceneStopsTheWindowUntilUndoBringsItBack()
    {
        var obsZip = RequireEngine();
        var ct = TestContext.Current.CancellationToken;
        await GameCaptureE2ETests.WithEngineAsync(obsZip, async run =>
        {
            var controller = run.Controller;
            await PrepareAsync(run, backdrop: true, ct);
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = CameraScene }, ct);
            var item = await CreateColorAsync(controller, CameraScene, CameraName, Red, 160, 90, enabled: true, ct);
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = SpareScene }, ct);
            var spare = (await controller.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = SpareScene, ["sourceName"] = CameraName, ["sceneItemEnabled"] = true }, ct)).GetProperty("sceneItemId").GetInt64();

            using var events = new FeedEvents(run.Supervisor.Current!.Channel);
            using var buffer = new FeedBuffer();
            using var feed = new EngineFrameFeedService(run.Supervisor, NullLogger<EngineFrameFeedService>.Instance);
            try
            {
                await OpenAsync(feed, buffer, FrameFeedChoice.Source(CameraName), ct);
                var shown = await FrameAsync(buffer, "The camera window didn't show her camera", Filled(Red, 640, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed her camera", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "Her camera didn't count as shown while the camera window showed it", ct);

                // Still in another scene: still there, still shown.
                await RemoveItemAsync(controller, SpareScene, spare, ct);
                await FrameAsync(buffer, "The camera window stopped showing her camera when it was taken out of one of its two scenes", Newer(shown.Sequence, Filled(Red, 640, 360)), ct);
                Assert.True(await ShowingAsync(controller, CameraName, ct), "Her camera stopped counting as shown when it was taken out of one of its two scenes.");
                Assert.Contains(CameraName, await InputNamesAsync(controller, ct));

                // Out of its last scene: deleted (the window only holds it weakly), and the window goes black.
                await RemoveItemAsync(controller, CameraScene, item, ct);
                await GoneAsync(controller, CameraName, "Taking her camera out of its last scene didn't delete it while the camera window showed it", ct);
                await NoNewFramesAsync(controller, buffer, "after her camera was deleted", ct);
                await StatusAsync(feed, FrameFeedStatus.SourceMissing, "The camera window didn't say her camera was gone", ct);
                await EventsAsync(controller, events, ct, false);
                Assert.False(run.EngineProcess.HasExited, "The engine stopped when her camera was deleted under the camera window.");

                // Undo makes it again by name, still outside the live scene: the window shows it without being asked.
                await CreateColorAsync(controller, CameraScene, CameraName, Green, 120, 90, enabled: true, ct);
                await FrameAsync(buffer, "The camera window didn't show her camera again after Undo", Filled(Green, 480, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed her camera again after Undo", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "Her camera didn't count as shown again after Undo", ct);
                await EventsAsync(controller, events, ct, false, true);

                // And the engine still draws the whole picture: only the blue backdrop is live.
                feed.SetChoice(FrameFeedChoice.Picture);
                await feed.Settled.WaitAsync(WaitLimit, ct);
                await FrameAsync(buffer, "The camera window didn't show the whole picture after her camera came back", Filled(Blue, 640, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed the whole picture", ct);
                await SettleAsync(controller, ct);
                AssertEvents(events, false, true);
            }
            finally
            {
                await CloseQuietlyAsync(feed);
            }
        }, ct, rootPrefix: "ss-camwin-feed-");
    }

    [Fact(Timeout = 300000)]
    public async Task DeletingHerCameraStopsTheWindowUntilACameraByThatNameIsBack()
    {
        var obsZip = RequireEngine();
        var ct = TestContext.Current.CancellationToken;
        await GameCaptureE2ETests.WithEngineAsync(obsZip, async run =>
        {
            var controller = run.Controller;
            await PrepareAsync(run, backdrop: true, ct);

            // Hidden in the live scene, so neither shown nor in the picture: libobs only lets go of a deleted source's
            // scene items while it draws their scene, and the live scene is drawn every frame.
            await CreateColorAsync(controller, run.Scene, CameraName, Red, 120, 90, enabled: false, ct);
            await FramesAsync(controller, 2, ct);
            Assert.False(await ShowingAsync(controller, CameraName, ct), "Her hidden camera was shown before the camera window opened, so the test can't tell what the window does.");

            using var events = new FeedEvents(run.Supervisor.Current!.Channel);
            using var buffer = new FeedBuffer();
            using var feed = new EngineFrameFeedService(run.Supervisor, NullLogger<EngineFrameFeedService>.Instance);
            try
            {
                await OpenAsync(feed, buffer, FrameFeedChoice.Source(CameraName), ct);
                await FrameAsync(buffer, "The camera window didn't show her camera", Filled(Red, 480, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed her camera", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "Her camera didn't count as shown while the camera window showed it", ct);
                AssertEvents(events);

                await controller.RequestAsync("RemoveInput", new JsonObject { ["inputName"] = CameraName }, ct);
                await GoneAsync(controller, CameraName, "Deleting her camera didn't delete it while the camera window showed it", ct);
                await NoNewFramesAsync(controller, buffer, "after her camera was deleted", ct);
                await StatusAsync(feed, FrameFeedStatus.SourceMissing, "The camera window didn't say her camera was gone", ct);
                await EventsAsync(controller, events, ct, false);

                // Undo makes it again by name: the window shows it without being asked.
                await CreateColorAsync(controller, run.Scene, CameraName, Green, 90, 90, enabled: false, ct);
                await FrameAsync(buffer, "The camera window didn't show her camera again after Undo", Filled(Green, 360, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed her camera again after Undo", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "Her camera didn't count as shown again after Undo", ct);
                await EventsAsync(controller, events, ct, false, true);

                await controller.RequestAsync("RemoveInput", new JsonObject { ["inputName"] = CameraName }, ct);
                await GoneAsync(controller, CameraName, "Deleting her camera again didn't delete it", ct);
                await NoNewFramesAsync(controller, buffer, "after her camera was deleted again", ct);
                await StatusAsync(feed, FrameFeedStatus.SourceMissing, "The camera window didn't say her camera was gone again", ct);
                await EventsAsync(controller, events, ct, false, true, false);

                // A source by another name isn't her camera...
                await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = CameraScene }, ct);
                await CreateColorAsync(controller, CameraScene, "Spare light", Yellow, 160, 90, enabled: true, ct);
                await SettleAsync(controller, ct);
                AssertEvents(events, false, true, false);
                Assert.False(buffer.Reader.IsActive, "The camera window showed something when a source by another name was added.");

                // ...until it's renamed to her camera's name, and it's outside the live scene.
                await controller.RequestAsync("SetInputName", new JsonObject { ["inputName"] = "Spare light", ["newInputName"] = CameraName }, ct);
                await FrameAsync(buffer, "The camera window didn't show the source renamed to her camera's name", Filled(Yellow, 640, 360), ct);
                await StatusAsync(feed, FrameFeedStatus.Running, "The camera window didn't say it showed the renamed source", ct);
                await UntilAsync(() => ShowingAsync(controller, CameraName, ct), "The renamed source didn't count as shown while the camera window showed it", ct);
                await EventsAsync(controller, events, ct, false, true, false, true);
            }
            finally
            {
                await CloseQuietlyAsync(feed);
            }
        }, ct, rootPrefix: "ss-camwin-feed-");
    }

    private static string RequireEngine()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the camera window end-to-end test.");
        var obsZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        SkipIfLive();
        return obsZip;
    }

    /// <summary>Never use the graphics card while someone on this PC is live: an NVENC session or a connection on port 1935 means wait.</summary>
    private static void SkipIfLive()
    {
        var streaming = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c => c.State == TcpState.Established && (c.RemoteEndPoint.Port == 1935 || c.LocalEndPoint.Port == 1935));
        Assert.SkipWhen(streaming, "Something on this PC is streaming (port 1935), so the camera window test waits.");
        Assert.SkipWhen(GameCaptureE2ETests.NvencSessions() > 0, "The graphics card is encoding a stream, so the camera window test waits.");
    }

    /// <summary>A small canvas, and a live scene with nothing in it but, when asked, a blue backdrop over all of it.</summary>
    private static async Task PrepareAsync(GameCaptureE2ETests.EngineRun run, bool backdrop, CancellationToken ct)
    {
        var controller = run.Controller;
        await controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 320, ["baseHeight"] = 180, ["outputWidth"] = 320, ["outputHeight"] = 180, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, ct);
        var items = (await controller.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = run.Scene }, ct))
            .GetProperty("sceneItems").EnumerateArray().Select(i => i.GetProperty("sceneItemId").GetInt64()).ToList();
        foreach (var item in items)
        {
            await RemoveItemAsync(controller, run.Scene, item, ct);
        }

        if (backdrop)
        {
            await CreateColorAsync(controller, run.Scene, "Backdrop", Blue, 320, 180, enabled: true, ct);
        }
    }

    /// <summary>A plain color source at the top left of <paramref name="scene"/>; returns its scene item.</summary>
    private static async Task<long> CreateColorAsync(ObsController controller, string scene, string name, Rgb color, int width, int height, bool enabled, CancellationToken ct)
    {
        var response = await controller.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = scene,
            ["inputName"] = name,
            ["inputKind"] = "color_source_v3",
            ["inputSettings"] = new JsonObject { ["color"] = color.Abgr, ["width"] = width, ["height"] = height },
            ["sceneItemEnabled"] = enabled,
        }, ct);
        return response.GetProperty("sceneItemId").GetInt64();
    }

    private static Task RemoveItemAsync(ObsController controller, string scene, long item, CancellationToken ct) =>
        controller.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = item }, ct);

    private static async Task<bool> ShowingAsync(ObsController controller, string name, CancellationToken ct) =>
        (await controller.RequestAsync("GetSourceActive", new JsonObject { ["sourceName"] = name }, ct)).GetProperty("videoShowing").GetBoolean();

    private static async Task<List<string>> InputNamesAsync(ObsController controller, CancellationToken ct) =>
        [.. (await controller.RequestAsync("GetInputList", null, ct)).GetProperty("inputs").EnumerateArray().Select(i => i.GetProperty("inputName").GetString()!)];

    /// <summary>Waits until the engine has deleted <paramref name="name"/>: it's no longer listed, and asking about it fails.</summary>
    private static async Task GoneAsync(ObsController controller, string name, string what, CancellationToken ct)
    {
        await UntilAsync(async () => !(await InputNamesAsync(controller, ct)).Contains(name), what, ct);
        var error = await Assert.ThrowsAsync<ObsRequestException>(() => ShowingAsync(controller, name, ct));
        Assert.Equal(ObsRequestException.ResourceNotFound, error.Code);
    }

    /// <summary>Opens the window on <paramref name="choice"/>, as big as the app's window at 1280x720.</summary>
    private static async Task OpenAsync(EngineFrameFeedService feed, FeedBuffer buffer, FrameFeedChoice choice, CancellationToken ct)
    {
        feed.SetMaxSize(1280, 720);
        feed.SetChoice(choice);
        feed.SetBuffer(buffer.Info);
        await feed.Settled.WaitAsync(WaitLimit, ct);
    }

    private static async Task CloseAsync(EngineFrameFeedService feed, CancellationToken ct)
    {
        feed.SetBuffer(null);
        await feed.Settled.WaitAsync(WaitLimit, ct);
    }

    /// <summary>Closes the window however the test went.</summary>
    private static async Task CloseQuietlyAsync(EngineFrameFeedService feed)
    {
        feed.SetBuffer(null);
        await Task.WhenAny(feed.Settled, Task.Delay(WaitLimit, CancellationToken.None));
    }

    private static async Task StatusAsync(EngineFrameFeedService feed, FrameFeedStatus wanted, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (feed.Status != wanted)
        {
            if (watch.Elapsed > WaitLimit)
            {
                Assert.Fail(Invariant($"{what} within {WaitLimit.TotalSeconds:0} s: it said {feed.Status}, wanted {wanted}."));
            }

            await Task.Delay(20, ct);
        }
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what, CancellationToken ct)
    {
        string? lastAnswer = null;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < WaitLimit)
        {
            try
            {
                if (await condition())
                {
                    return;
                }
            }
            catch (ObsRequestException ex)
            {
                lastAnswer = ex.Message;
            }

            await Task.Delay(50, ct);
        }

        Assert.Fail(Invariant($"{what} within {WaitLimit.TotalSeconds:0} s. Last answer: {lastAnswer ?? "none"}."));
    }

    /// <summary>Waits until the engine has drawn <paramref name="count"/> more frames of the canvas.</summary>
    private static async Task FramesAsync(ObsController controller, int count, CancellationToken ct)
    {
        var target = await RenderedAsync(controller, ct) + count;
        var watch = Stopwatch.StartNew();
        long drawn;
        while ((drawn = await RenderedAsync(controller, ct)) < target)
        {
            if (watch.Elapsed > WaitLimit)
            {
                Assert.Fail(Invariant($"The engine didn't draw {count} frames within {WaitLimit.TotalSeconds:0} s: it got to {drawn} of {target}."));
            }

            await Task.Delay(15, ct);
        }
    }

    private static async Task<long> RenderedAsync(ObsController controller, CancellationToken ct) =>
        (await controller.RequestAsync("GetStats", null, ct)).GetProperty("renderTotalFrames").GetInt64();

    /// <summary>A third of a second for the engine to do anything it's still going to.</summary>
    private static Task SettleAsync(ObsController controller, CancellationToken ct) => FramesAsync(controller, 10, ct);

    /// <summary>Waits for the camera window's latest picture to pass <paramref name="check"/>, and fails with what was wrong with the last one.</summary>
    private static async Task<Frame> FrameAsync(FeedBuffer buffer, string what, Func<Frame, string?> check, CancellationToken ct)
    {
        string? problem = null;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < WaitLimit)
        {
            ct.ThrowIfCancellationRequested();
            if (buffer.Reader.IsActive && buffer.TryRead() is { } frame)
            {
                problem = check(frame);
                if (problem is null)
                {
                    return frame;
                }
            }

            await buffer.WaitAsync(TimeSpan.FromMilliseconds(100));
        }

        var state = buffer.Reader.IsActive ? "" : " The buffer said there was no picture.";
        Assert.Fail(Invariant($"{what} within {WaitLimit.TotalSeconds:0} s: {problem ?? "no picture"}.{state}"));
        return null!;
    }

    /// <summary>The buffer says there's no picture, and the engine writes no more pictures into it and stops signalling.</summary>
    private static async Task NoNewFramesAsync(ObsController controller, FeedBuffer buffer, string when, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (buffer.Reader.IsActive)
        {
            Assert.True(watch.Elapsed < WaitLimit, Invariant($"The camera window's buffer still said it had a picture {when}, {WaitLimit.TotalSeconds:0} s on."));
            await buffer.WaitAsync(TimeSpan.FromMilliseconds(100));
        }

        var sequence = buffer.Reader.FrameSequence;

        // The engine signals once more as it marks the buffer, so the window goes black; nothing may follow.
        await FramesAsync(controller, 2, ct);
        buffer.DrainSignal();
        await FramesAsync(controller, 10, ct);
        Assert.False(buffer.TakeSignal(), Invariant($"The engine still signalled new pictures {when}."));
        Assert.True(buffer.Reader.FrameSequence == sequence, Invariant($"The engine still wrote pictures {when}: picture {buffer.Reader.FrameSequence}, after {sequence}."));
        Assert.False(buffer.Reader.IsActive, Invariant($"The camera window's buffer said it had a picture again {when}."));
    }

    /// <summary>Her padded, faded camera on its own: its own half half see-through red over black, the padding black.</summary>
    private static Func<Frame, string?> PaddedCamera(int width, int height) => frame =>
        Size(frame, width, height)
        ?? Expect("the camera's half", frame.In(0, 0, 0.5, 1), s => s.IsFadedRed, "half see-through red over black")
        ?? Expect("the padding", frame.In(0.5, 0, 1, 1), s => s.IsBlack, "black");

    /// <summary>The whole 320x180 picture with only her padded, faded camera in it, at the top left.</summary>
    private static string? LiveCamera(Frame frame) =>
        Size(frame, 640, 360)
        ?? Expect("her camera", frame.In(0, 0, 0.5, 0.5), s => s.IsFadedRed, "half see-through red over black")
        ?? Expect("its padding", frame.In(0.5, 0, 1, 0.5), s => s.IsBlack, "black")
        ?? Expect("the empty bottom half", frame.In(0, 0.5, 1, 1), s => s.IsBlack, "black");

    private static Func<Frame, string?> Filled(Rgb color, int width, int height) => frame =>
        Size(frame, width, height) ?? Expect("the picture", frame.In(0, 0, 1, 1), s => s.Is(color), color.ToString());

    /// <summary>Only a picture written after picture <paramref name="sequence"/> counts.</summary>
    private static Func<Frame, string?> Newer(uint sequence, Func<Frame, string?> check) => frame =>
        frame.Sequence > sequence ? check(frame) : Invariant($"the latest picture, {frame.Sequence}, was from before");

    private static string? Size(Frame frame, int width, int height) =>
        frame.Width == width && frame.Height == height ? null : Invariant($"the picture was {frame.Width}x{frame.Height}, wanted {width}x{height}");

    private static string? Expect(string where, Spread seen, Func<Spread, bool> ok, string wanted) =>
        ok(seen) ? null : Invariant($"{where} was {seen}, wanted {wanted}");

    /// <summary>Waits until the engine has told the app about <paramref name="found"/>'s changes, then checks no more follow.</summary>
    private static async Task EventsAsync(ObsController controller, FeedEvents events, CancellationToken ct, params bool[] found)
    {
        var watch = Stopwatch.StartNew();
        while (events.Seen.Length < found.Length && watch.Elapsed < WaitLimit)
        {
            await Task.Delay(20, ct);
        }

        await SettleAsync(controller, ct);
        AssertEvents(events, found);
    }

    /// <summary>The engine told the app, on its own, exactly these changes: her camera in this window found, or not.</summary>
    private static void AssertEvents(FeedEvents events, params bool[] found)
    {
        var seen = events.Seen;
        var said = seen.Length == 0 ? "nothing" : string.Join(", ", seen.Select(e => e.GetRawText()));
        var wanted = string.Join(", ", found.Select(f => f ? "true" : "false"));
        Assert.True(seen.Length == found.Length && seen.Select(e => e.GetProperty("found").GetBoolean()).SequenceEqual(found),
            Invariant($"The engine should have told the app found: [{wanted}] about the camera window; it said {said}."));
        foreach (var change in seen)
        {
            var aboutHerCamera = change.GetProperty("sourceName").GetString() == CameraName
                && !(change.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True)
                && change.GetProperty("feed").GetInt64() is var feed && feed > 0 && feed == seen[0].GetProperty("feed").GetInt64();
            Assert.True(aboutHerCamera, Invariant($"Each change should be about her camera in this one window, and not a failure; the engine said {said}."));
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>The window's half of the camera window, as the app makes it: the memory the engine draws into, and the event it sets after each picture.</summary>
    private sealed unsafe class FeedBuffer : IDisposable
    {
        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;
        private readonly EventWaitHandle _signal;
        private readonly byte[] _scratch = new byte[PreviewBufferLayout.SlotSize(CapacityWidth, CapacityHeight)];

        public FeedBuffer()
        {
            var length = PreviewBufferLayout.TotalSize(CapacityWidth, CapacityHeight);
            _file = MemoryMappedFile.CreateNew(null, length, MemoryMappedFileAccess.ReadWrite);
            _view = _file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset);
            Reader = new PreviewBufferReader(pointer + _view.PointerOffset, length);
            Info = new FrameFeedBufferInfo(_file.SafeMemoryMappedFileHandle.DangerousGetHandle(), length, CapacityWidth, CapacityHeight, _signal.SafeWaitHandle.DangerousGetHandle());
        }

        public PreviewBufferReader Reader { get; }

        public FrameFeedBufferInfo Info { get; }

        public Task WaitAsync(TimeSpan timeout) => Task.Run(() => _signal.WaitOne(timeout));

        /// <summary>Whether the engine has signalled since the last wait (which this counts as).</summary>
        public bool TakeSignal() => _signal.WaitOne(0);

        public void DrainSignal()
        {
            while (_signal.WaitOne(0))
            {
            }
        }

        /// <summary>The latest picture, copied out so the engine can't change it while it's checked.</summary>
        public Frame? TryRead() =>
            Reader.TryReadLatest(_scratch, out var frame)
                ? new Frame(frame.Width, frame.Height, frame.Stride, frame.Sequence, _scratch.AsSpan(0, frame.Stride * frame.Height).ToArray())
                : null;

        public void Dispose()
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
            _signal.Dispose();
        }
    }

    /// <summary>One picture from the camera window, in the engine's byte order (blue, green, red, alpha).</summary>
    private sealed class Frame(int width, int height, int stride, uint sequence, byte[] pixels)
    {
        /// <summary>How far in from a region's edges to look: scaling blurs a pixel or two where colors meet.</summary>
        private const int Margin = 4;

        public int Width => width;

        public int Height => height;

        public uint Sequence => sequence;

        public Rgb At(int x, int y)
        {
            var i = (y * stride) + (x * PreviewBufferLayout.BytesPerPixel);
            return new Rgb(pixels[i + 2], pixels[i + 1], pixels[i]);
        }

        /// <summary>The lowest and highest of each color over part of the picture, given as fractions of its size.</summary>
        public Spread In(double left, double top, double right, double bottom)
        {
            var x0 = (int)Math.Round(left * width) + Margin;
            var x1 = (int)Math.Round(right * width) - Margin;
            var y0 = (int)Math.Round(top * height) + Margin;
            var y1 = (int)Math.Round(bottom * height) - Margin;
            if (x0 >= x1 || y0 >= y1)
            {
                throw new ArgumentException(Invariant($"A {width}x{height} picture is too small to check {left}-{right} by {top}-{bottom}."));
            }

            byte lowR = 255, lowG = 255, lowB = 255, highR = 0, highG = 0, highB = 0;
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var pixel = At(x, y);
                    lowR = Math.Min(lowR, pixel.R);
                    lowG = Math.Min(lowG, pixel.G);
                    lowB = Math.Min(lowB, pixel.B);
                    highR = Math.Max(highR, pixel.R);
                    highG = Math.Max(highG, pixel.G);
                    highB = Math.Max(highB, pixel.B);
                }
            }

            return new Spread(new Rgb(lowR, lowG, lowB), new Rgb(highR, highG, highB));
        }
    }

    /// <summary>The lowest and highest of each color over a region.</summary>
    private readonly record struct Spread(Rgb Low, Rgb High)
    {
        public bool IsBlack => High.R <= 8 && High.G <= 8 && High.B <= 8;

        /// <summary>One even red, somewhere between black and full red, and no other color.</summary>
        public bool IsFadedRed => High.G <= 8 && High.B <= 8 && Low.R >= 40 && High.R <= 230 && High.R - Low.R <= 4;

        public int MidR => (Low.R + High.R) / 2;

        public bool Is(Rgb color) => Low.Near(color) && High.Near(color);

        public override string ToString() => Low == High ? Low.ToString() : $"{Low} to {High}";
    }

    private readonly record struct Rgb(byte R, byte G, byte B)
    {
        /// <summary>As a color source's color setting: alpha, blue, green, red.</summary>
        public long Abgr => 0xFF000000L | ((long)B << 16) | ((long)G << 8) | R;

        public bool Near(Rgb other) => Math.Abs(R - other.R) <= 8 && Math.Abs(G - other.G) <= 8 && Math.Abs(B - other.B) <= 8;

        public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    }

    /// <summary>Every camera window change the engine sends the app on its own, in order.</summary>
    private sealed class FeedEvents : IDisposable
    {
        private readonly object _gate = new();
        private readonly List<JsonElement> _seen = [];
        private readonly EngineChannel _channel;

        public FeedEvents(EngineChannel channel)
        {
            _channel = channel;
            _channel.EventReceived += OnEvent;
        }

        public JsonElement[] Seen
        {
            get
            {
                lock (_gate)
                {
                    return [.. _seen];
                }
            }
        }

        public void Dispose() => _channel.EventReceived -= OnEvent;

        private void OnEvent(string type, JsonElement data)
        {
            if (type == EngineProtocol.FrameFeedChanged)
            {
                lock (_gate)
                {
                    _seen.Add(data.Clone());
                }
            }
        }
    }
}
