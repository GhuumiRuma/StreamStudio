using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.Layouts;

/// <summary>Undo and redo in TikTok's own picture, kept apart from the normal (Twitch) picture's.</summary>
[Collection("ObsStudioService static timing")]
public sealed class LayoutHistoryTikTokTests : IDisposable
{
    private static readonly LayoutTarget TikTokScene = new("Scene", LayoutPicture.TikTok);

    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));

    public LayoutHistoryTikTokTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    [Fact]
    public async Task TikTokChangeCanBeUndoneAndRedoneWithoutTouchingTwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var place = camera.Transform with { PositionX = 300, PositionY = 1200 };

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, place)] }, ct));

        Assert.Equal(place, tiktok.PlaceOf("Scene", camera.Id));
        Assert.Equal(0, X(server, "Camera"));
        Assert.Equal("Move Camera", history.PeekUndo(TikTokScene)?.Description);
        Assert.Null(history.PeekUndo("Scene"));
        Assert.Null(history.PeekUndo(new LayoutTarget("Scene")));

        // Before the change it followed the normal picture, so Undo makes it follow again.
        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
        Assert.True(Assert.Single(tiktok.Applied[^1].Changes).Reset);
        Assert.Null(history.PeekUndo(TikTokScene));
        Assert.Equal("Move Camera", history.PeekRedo(TikTokScene)?.Description);

        Assert.True(await history.RedoAsync(TikTokScene, ct));
        Assert.Equal(place, tiktok.PlaceOf("Scene", camera.Id));
        Assert.False(await history.RedoAsync(TikTokScene, ct));
        Assert.Equal(0, X(server, "Camera"));
        Assert.Empty(LayoutRequests(server));
        Assert.All(tiktok.Applied, a => Assert.Equal("Scene", a.Scene));
    }

    [Fact]
    public async Task MatchTwitchCanBeUndone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        var place = camera.Transform with { PositionX = 40, ScaleX = 2, ScaleY = 2 };
        tiktok.SetQuietly("Scene", camera.Id, place);

        // The title already follows the normal picture, so only the camera changes.
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Match Twitch") { Picture = LayoutPicture.TikTok, MatchMain = [camera.Id, title.Id, camera.Id] }, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
        var reset = Assert.Single(tiktok.Applied[^1].Changes);
        Assert.Equal(camera.Id, reset.Id);
        Assert.True(reset.Reset);

        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Equal(place, tiktok.PlaceOf("Scene", camera.Id));

        Assert.True(await history.RedoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));

        // Nothing left that has a place of its own.
        Assert.False(await history.ChangeAsync(new LayoutChange("Scene", "Match Twitch") { Picture = LayoutPicture.TikTok, MatchMain = [camera.Id, title.Id] }, ct));
        Assert.Equal("Match Twitch", history.PeekUndo(TikTokScene)?.Description);
    }

    [Fact]
    public async Task TikTokNudgesCloseTogetherAreOneStep()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");

        await NudgeTikTokAsync(history, tiktok, camera.Id, 10, ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await NudgeTikTokAsync(history, tiktok, camera.Id, 10, ct);
        Assert.Equal(20, tiktok.PlaceOf("Scene", camera.Id)?.PositionX);

        // A pause starts a new step.
        _time.Advance(TimeSpan.FromSeconds(2));
        await NudgeTikTokAsync(history, tiktok, camera.Id, 1, ct);

        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Equal(20, tiktok.PlaceOf("Scene", camera.Id)?.PositionX);
        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
        Assert.Null(history.PeekUndo(TikTokScene));
    }

    [Fact]
    public async Task TwitchAndTikTokKeepTheirOwnHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var place = camera.Transform with { PositionY = 1500 };

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera on TikTok") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, place)] }, ct));
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera on Twitch") { Transforms = [new(camera.Id, camera.Transform with { PositionX = 100 })] }, ct));
        Assert.Equal(100, X(server, "Camera"));

        // The two pictures keep their own steps, but a new change in either one empties Redo for both (one global order).
        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Camera"));
        Assert.Equal(place, tiktok.PlaceOf("Scene", camera.Id));
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera on TikTok again") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, place with { PositionY = 1600 })] }, ct));
        Assert.Null(history.PeekRedo("Scene"));

        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
        Assert.Equal(0, X(server, "Camera"));
        Assert.False(await history.RedoAsync("Scene", ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
    }

    [Fact]
    public async Task TikTokChangeThatMovesNothingIsNotKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var view = tiktok.Read("Scene")!;
        var camera = view.Scene.Items.Single(i => i.SourceName == "Camera");

        Assert.False(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform), new(999, camera.Transform with { PositionX = 5 })] }, ct));

        Assert.Empty(tiktok.Applied);
        Assert.Null(history.PeekUndo(TikTokScene));
    }

    [Fact]
    public async Task TikTokAChangeThatWasAlreadyPutBackEndsThePress()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        var titlePlace = title.Transform with { PositionY = 1700 };

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Title") { Picture = LayoutPicture.TikTok, Transforms = [new(title.Id, titlePlace)] }, ct));
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));
        tiktok.SetQuietly("Scene", camera.Id, null);
        var applied = tiktok.Applied.Length;

        // The camera already follows the normal picture again: that press ends there, and the next one takes the title.
        Assert.False(await history.UndoAsync(TikTokScene, ct));
        Assert.Equal("Move Title", history.PeekUndo(TikTokScene)?.Description);
        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", title.Id));
        Assert.Equal(title.Id, Assert.Single(Assert.Single(tiktok.Applied[applied..]).Changes).Id);
        Assert.Null(history.PeekUndo(TikTokScene));

        Assert.True(await history.RedoAsync(TikTokScene, ct));
        Assert.True(await history.RedoAsync(TikTokScene, ct));
        Assert.Equal(titlePlace, tiktok.PlaceOf("Scene", title.Id));
        Assert.Equal(50, tiktok.PlaceOf("Scene", camera.Id)?.PositionX);
    }

    [Fact]
    public async Task TikTokUndoStepsOverThingsThatWereDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Title") { Picture = LayoutPicture.TikTok, Transforms = [new(title.Id, title.Transform with { PositionY = 1700 })] }, ct));
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));
        await studio.RemoveItemAsync("Scene", camera.Id, ct);
        await WaitUntilAsync(() => !studio.State.FindScene("Scene")!.Contains("Camera"), ct);

        Assert.False(await history.UndoAsync(TikTokScene, ct));
        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", title.Id));
        Assert.Null(history.PeekUndo(TikTokScene));
        Assert.Equal("Move Title", history.PeekRedo(TikTokScene)?.Description);
    }

    [Fact]
    public async Task FailedTikTokUndoKeepsTheStepForARetry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));

        tiktok.FailNextApply(new InvalidOperationException("The video engine didn't answer. Try again in a moment."));
        Assert.False(await history.UndoAsync(TikTokScene, ct));

        Assert.NotNull(history.PeekUndo(TikTokScene));
        Assert.NotNull(tiktok.PlaceOf("Scene", camera.Id));

        Assert.True(await history.UndoAsync(TikTokScene, ct));
        Assert.Null(tiktok.PlaceOf("Scene", camera.Id));
    }

    [Fact]
    public async Task TikTokHistoryIsForgottenWhenTheVideoEngineDisconnects()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));

        await controller.DisconnectAsync();

        await WaitUntilAsync(() => !studio.State.Connected && history.PeekUndo(TikTokScene) is null, ct);
    }

    [Fact]
    public async Task TikTokHistoryOfADeletedSceneIsForgotten()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(s =>
        {
            s.AddScene("Scene 2");
            s.AddInput("Other", "image_source", new JsonObject(), "Scene 2");
            s.ProgramScene = "Scene";
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new FakeTikTokLayout(studio);
        using var history = Create(studio, tiktok);
        var camera = Find(studio, "Camera");
        var other = Find(studio, "Other", "Scene 2");
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene 2", "Move Other") { Picture = LayoutPicture.TikTok, Transforms = [new(other.Id, other.Transform with { PositionX = 60 })] }, ct));

        await studio.RemoveSceneAsync("Scene 2", ct);

        await WaitUntilAsync(() => history.PeekUndo(new LayoutTarget("Scene 2", LayoutPicture.TikTok)) is null, ct);
        Assert.Equal("Move Camera", history.PeekUndo(TikTokScene)?.Description);
    }

    [Fact]
    public async Task TikTokChangeNeedsTheBuiltInEngine()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance);
        var camera = Find(studio, "Camera");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Picture = LayoutPicture.TikTok, Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));

        Assert.Equal("Arranging TikTok's picture needs the built-in video engine.", failure.Message);
        Assert.Null(history.PeekUndo(TikTokScene));
        Assert.False(await history.UndoAsync(TikTokScene, ct));

        // The normal picture still works.
        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Move Camera") { Transforms = [new(camera.Id, camera.Transform with { PositionX = 50 })] }, ct));
        Assert.Equal(50, X(server, "Camera"));
    }

    [Fact]
    public async Task ActivePictureStartsOnTwitch()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio, new FakeTikTokLayout(studio));

        Assert.Equal(LayoutPicture.Main, history.ActivePicture);
        history.ActivePicture = LayoutPicture.TikTok;
        history.ActiveScene = "Scene";

        Assert.Equal(LayoutPicture.TikTok, history.ActivePicture);
        Assert.Equal("Scene", history.ActiveScene);
    }

    [Fact]
    public void MovedRemembersWhatFollowedTheNormalPicture()
    {
        var camera = new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 1, true, false, false, ObsTransform.Identity);
        var title = new ObsSceneItem(2, "Title", "text_gdiplus_v3", ObsSourceKind.Text, 0, true, false, false, ObsTransform.Identity with { PositionY = 40 });

        var step = LayoutStep.Moved("Scene", "Line up", [camera, title], [new(1, camera.Transform with { PositionX = 10 }), new(2, title.Transform with { PositionX = 20 })], new HashSet<int> { 1 }) with { Picture = LayoutPicture.TikTok };

        Assert.True(step.Before.Single(b => b.Id == 1).FollowsMain);
        Assert.False(step.Before.Single(b => b.Id == 2).FollowsMain);
        Assert.All(step.After, a => Assert.False(a.FollowsMain));
        Assert.Equal(new LayoutTarget("Scene", LayoutPicture.TikTok), step.Target);
    }

    private LayoutHistory Create(IObsStudio studio, ITikTokLayout tiktok) => new(studio, _time, NullLogger<LayoutHistory>.Instance, tiktok);

    private static double? X(FakeObsServer server, string sourceName, string sceneName = "Scene") => Item(server, sourceName, sceneName).Transform["positionX"]?.Deserialize<double>();

    private static async Task NudgeTikTokAsync(ILayoutHistory history, FakeTikTokLayout tiktok, int id, double dx, CancellationToken ct)
    {
        var item = tiktok.Read("Scene")!.Scene.Items.Single(i => i.Id == id);
        await history.ChangeAsync(new LayoutChange("Scene", "Nudge")
        {
            Picture = LayoutPicture.TikTok,
            Transforms = [new(id, item.Transform with { PositionX = item.Transform.PositionX + dx })],
            MergeKey = $"nudge:{id}",
        }, ct);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition() && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(20, ct);
        }

        Assert.True(condition());
    }
}
