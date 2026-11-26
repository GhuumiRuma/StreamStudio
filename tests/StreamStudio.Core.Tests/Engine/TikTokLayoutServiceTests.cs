using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tests.Presentation;
using StreamStudio.Engine.Contracts.Ipc;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>TikTok's own picture in the built-in engine: read, changed, and shown in the live picture while she arranges it.</summary>
[Collection("ObsStudioService static timing")]
public sealed class TikTokLayoutServiceTests : IDisposable
{
    private const string NoEngine = "The video engine isn't running right now. Try again in a moment.";

    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    public TikTokLayoutServiceTests()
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
    public async Task ShowsTheScenesTikTokPictureWhileSheArrangesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);
        var changes = 0;
        service.Changed += (_, _) => Interlocked.Increment(ref changes);

        await service.EditAsync("Scene", ct);
        await service.Settled;

        Assert.Equal("Scene", service.Editing);
        Assert.Equal(["on Scene"], tiktok.Previews);
        var view = Assert.IsType<TikTokLayoutView>(service.View);
        Assert.Equal(studio.State.FindScene("Scene")!.Items.Select(i => i.SourceName), view.Scene.Items.Select(i => i.SourceName));
        Assert.Equal(ObsSourceKind.Camera, view.Scene.Items.Single(i => i.SourceName == "Camera").Kind);
        Assert.Equal(view.Scene.Items.Select(i => i.Id).Order(), view.Following.Order());
        Assert.Empty(view.Hidden);
        Assert.Equal((1080, 1920), (view.Width, view.Height));
        Assert.Null(service.Problem);
        Assert.True(Volatile.Read(ref changes) >= 2, "Changed is raised when arranging starts and again once the picture is read");

        await service.EditAsync("Scene", ct);
        Assert.Equal(["on Scene"], tiktok.Previews);

        await service.EditAsync(null, ct);
        Assert.Null(service.Editing);
        Assert.Null(service.View);
        Assert.Equal(["on Scene", "off"], tiktok.Previews);
    }

    [Fact]
    public async Task ChangesGoToTheEngineAndItsAnswerIsShownWithoutAskingAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        var place = ObsTransform.Identity with { PositionX = 40, PositionY = 1200, ScaleX = 0.5, ScaleY = 0.5 };
        TikTokItemChange[] changes = [new(camera.Id) { Transform = place }, new(title.Id) { Shown = false }];

        await service.ApplyAsync("Scene", changes, ct);
        await service.Settled;

        var sent = Assert.Single(tiktok.Sets);
        Assert.Equal("Scene", (string?)sent["sceneName"]);
        Assert.Equal(new JsonArray(changes.Select(c => (JsonNode)c.ToJson()).ToArray()).ToJsonString(), sent["items"]!.ToJsonString());
        var view = service.View!;
        Assert.False(view.Follows(camera.Id));
        Assert.True(view.Follows(title.Id));
        var moved = view.Scene.Items.Single(i => i.Id == camera.Id).Transform;
        Assert.Equal((40d, 1200d, 0.5d), (moved.PositionX, moved.PositionY, moved.ScaleX));
        Assert.True(view.IsHidden(title.Id));
        Assert.False(view.Scene.Items.Single(i => i.Id == title.Id).Enabled);

        // The engine also says TikTok's picture changed, but the answer already has it.
        Assert.Equal(1, tiktok.Gets);

        await service.ApplyAsync("Scene", [], ct);
        Assert.Single(tiktok.Sets);
    }

    [Fact]
    public async Task ReadsAgainWhenTheEngineSaysTheScenesTikTokPictureChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        var engine = harness.Launcher.Latest!;
        using var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;
        var title = Find(studio, "Title");
        tiktok.Set(title.Id, place: null, shown: false);

        Assert.True(engine.SendEvent(EngineProtocol.TikTokLayoutChanged, new JsonObject { ["sceneName"] = "Another scene" }));
        await RoundTripAsync(harness, ct);
        await service.Settled;
        Assert.False(service.View!.IsHidden(title.Id));
        Assert.Equal(1, tiktok.Gets);

        Assert.True(engine.SendEvent(EngineProtocol.TikTokLayoutChanged, new JsonObject { ["sceneName"] = "Scene" }));
        await harness.WaitUntilAsync(() => service.View?.IsHidden(title.Id) == true, "TikTok's picture to be read again");
    }

    [Fact]
    public async Task ReadsAgainWhenTheNormalPictureChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;
        var camera = Find(studio, "Camera");
        var x = camera.Transform.PositionX + 100;

        await studio.SetTransformAsync("Scene", camera.Id, camera.Transform with { PositionX = x }, ct);

        await harness.WaitUntilAsync(
            () => service.View?.Scene.Items.SingleOrDefault(i => i.Id == camera.Id)?.Transform.PositionX == x,
            "the camera, which follows the normal picture, to be read again");
        Assert.True(service.View!.Follows(camera.Id));
    }

    [Fact]
    public async Task SaysPlainlyWhenTheSceneIsGone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);

        Assert.Null(await service.GetAsync("Gone", ct));

        await service.EditAsync("Gone", ct);
        await service.Settled;

        Assert.Equal("Gone", service.Editing);
        Assert.Null(service.View);
        Assert.Equal("That scene isn't there any more.", service.Problem);
    }

    [Theory]
    [InlineData(EngineStatus.ResourceNotFound, "That isn't in the scene any more. It may have just been removed.")]
    [InlineData(EngineStatus.InvalidRequestField, "TikTok's picture couldn't be changed that way.")]
    public async Task RefusedChangesAreSaidPlainlyAndChangeNothing(int code, string message)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;
        var before = service.View;
        tiktok.RefuseNextSet = code;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApplyAsync("Scene", [new TikTokItemChange(Find(studio, "Camera").Id) { Shown = false }], ct));

        Assert.Equal(message, refused.Message);
        Assert.Same(before, service.View);
        Assert.Null(service.Problem);
    }

    [Fact]
    public async Task WaitsForTheVideoEngineAndShowsThePictureOnceItStarts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { Extra = tiktok.Handle };
        using var service = Create(harness, studio);

        var notRunning = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApplyAsync("Scene", [new TikTokItemChange(Find(studio, "Camera").Id) { Shown = false }], ct));
        Assert.Equal(NoEngine, notRunning.Message);

        await service.EditAsync("Scene", ct);
        await service.Settled;
        Assert.Equal(NoEngine, service.Problem);
        Assert.Null(service.View);

        await harness.StartRunningAsync();

        await harness.WaitUntilAsync(
            () => service.View is not null && service.Problem is null && tiktok.Previews.Count == 1,
            "TikTok's picture to be shown and read once the engine started");
        Assert.Equal(["on Scene"], tiktok.Previews);
    }

    [Fact]
    public async Task ShowsTikToksPictureAgainOnTheEngineThatReplacesOneThatStopped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        using var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;

        harness.Launcher.Latest!.Crash();
        var second = await harness.WaitForRunningEngineAsync(2);

        await harness.WaitUntilAsync(
            () => second.LastHandled(EngineProtocol.SetTikTokPreview) is { } shown
                && shown.GetProperty("enabled").GetBoolean()
                && shown.GetProperty("sceneName").GetString() == "Scene",
            "the new engine to show TikTok's picture of the scene being arranged");
        await harness.WaitUntilAsync(() => second.HandledTypes.Contains(EngineProtocol.GetTikTokLayout), "the new engine to be asked for TikTok's picture");
        Assert.Equal("Scene", service.Editing);
    }

    [Fact]
    public async Task StopsListeningOnceDisposed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new TikTokEngine(studio);
        await using var harness = await StartEngineAsync(tiktok);
        var service = Create(harness, studio);
        await service.EditAsync("Scene", ct);
        await service.Settled;

        service.Dispose();
        service.Dispose();
        Assert.True(harness.Launcher.Latest!.SendEvent(EngineProtocol.TikTokLayoutChanged, new JsonObject { ["sceneName"] = "Scene" }));
        await RoundTripAsync(harness, ct);
        await service.Settled;
        await service.EditAsync("Another scene", ct);

        Assert.Equal(1, tiktok.Gets);
        Assert.Equal(["on Scene"], tiktok.Previews);
        Assert.Equal("Scene", service.Editing);
    }

    [Fact]
    public async Task A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        await using var harness = new EngineTestHarness();
        var studio = StubInterface.Create<IObsStudio>();
        StubInterface.Of(studio).Set("State", ObsStudioState.Disconnected("Stream Studio overlay"));
        var log = new CaptureLogger<TikTokLayoutService>();
        using var service = new TikTokLayoutService(harness.Supervisor, studio, log);
        var later = 0;
        service.Changed += (sender, _) =>
        {
            Assert.Same(service, sender);
            throw new InvalidOperationException("The page broke.");
        };
        service.Changed += (_, _) => Interlocked.Increment(ref later);

        await service.EditAsync("Scene", TestContext.Current.CancellationToken);

        Assert.Equal("Scene", service.Editing);
        Assert.Equal(0, Volatile.Read(ref later));
        Assert.Contains(log.Messages, m => m.StartsWith("Warning: A TikTok picture listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
    }

    private static TikTokLayoutService Create(EngineTestHarness harness, IObsStudio studio) =>
        new(harness.Supervisor, studio, NullLogger<TikTokLayoutService>.Instance);

    private static async Task<EngineTestHarness> StartEngineAsync(TikTokEngine tiktok)
    {
        var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { Extra = tiktok.Handle };
        try
        {
            await harness.StartRunningAsync();
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }

        tiktok.Process = harness.Launcher.Latest;
        return harness;
    }

    /// <summary>Once this returns, every note the engine sent before it has been handled (they share one pipe, in order).</summary>
    private static async Task RoundTripAsync(EngineTestHarness harness, CancellationToken ct)
    {
        var connection = await harness.ConnectionAsync();
        await connection.Channel.RequestAsync("GetStreamStatus", new JsonObject(), TimeSpan.FromSeconds(5), ct);
    }

    /// <summary>TikTok's picture as the fake engine keeps it, answered the way the real engine answers.</summary>
    private sealed class TikTokEngine(IObsStudio studio)
    {
        private static readonly (bool Ok, int Code, string? Comment, JsonNode? Response) NotFound =
            (false, EngineStatus.ResourceNotFound, "No scene with that name.", null);

        private readonly object _gate = new();
        private readonly Dictionary<int, (ObsTransform? Place, bool Shown)> _items = [];
        private readonly List<string> _previews = [];
        private readonly List<JsonObject> _sets = [];
        private int _gets;

        /// <summary>The engine that says "TikTok's picture changed" after a change, as the real one does.</summary>
        public FakeEngineProcess? Process { get; set; }

        /// <summary>The next change is refused with this code.</summary>
        public int? RefuseNextSet { get; set; }

        public int Gets => Volatile.Read(ref _gets);

        /// <summary>Each EngineSetTikTokPreview it got: "on" and the scene, or "off".</summary>
        public IReadOnlyList<string> Previews { get { lock (_gate) return [.. _previews]; } }

        /// <summary>Each EngineSetTikTokLayout it got.</summary>
        public IReadOnlyList<JsonObject> Sets { get { lock (_gate) return [.. _sets]; } }

        /// <summary>Changes TikTok's picture behind the app's back (another window, a restored backup, ...).</summary>
        public void Set(int id, ObsTransform? place, bool shown = true)
        {
            lock (_gate) _items[id] = (place, shown);
        }

        public (bool Ok, int Code, string? Comment, JsonNode? Response)? Handle(string type, JsonElement data)
        {
            var sceneName = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("sceneName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var scene = sceneName is null ? null : studio.State.FindScene(sceneName);
            switch (type)
            {
                case EngineProtocol.SetTikTokPreview:
                    {
                        var on = data.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True;
                        if (on && scene is null)
                        {
                            return NotFound;
                        }

                        lock (_gate) _previews.Add(on ? $"on {sceneName}" : "off");
                        return (true, EngineStatus.Success, null, null);
                    }

                case EngineProtocol.GetTikTokLayout:
                    Interlocked.Increment(ref _gets);
                    return scene is null ? NotFound : (true, EngineStatus.Success, null, Answer(scene));

                case EngineProtocol.SetTikTokLayout:
                    {
                        lock (_gate) _sets.Add(JsonNode.Parse(data.GetRawText())!.AsObject());
                        if (RefuseNextSet is { } code)
                        {
                            RefuseNextSet = null;
                            return (false, code, "Refused by the test.", null);
                        }

                        if (scene is null)
                        {
                            return NotFound;
                        }

                        lock (_gate)
                        {
                            foreach (var item in data.GetProperty("items").EnumerateArray())
                            {
                                var id = item.GetProperty("sceneItemId").GetInt32();
                                var (place, shown) = _items.TryGetValue(id, out var now) ? now : (null, true);
                                if (item.TryGetProperty("reset", out var reset) && reset.ValueKind == JsonValueKind.True) place = null;
                                if (item.TryGetProperty("shown", out var s)) shown = s.GetBoolean();
                                if (item.TryGetProperty("sceneItemTransform", out var t)) place = ObsTransform.FromJson(t);
                                _items[id] = (place, shown);
                            }
                        }

                        Process?.SendEvent(EngineProtocol.TikTokLayoutChanged, new JsonObject { ["sceneName"] = sceneName });
                        return (true, EngineStatus.Success, null, Answer(scene));
                    }

                default:
                    return null;
            }
        }

        /// <summary>Items bottom first; one with no place of its own reports where the normal picture has it.</summary>
        private JsonObject Answer(ObsScene scene)
        {
            var items = new JsonArray();
            lock (_gate)
            {
                foreach (var item in Enumerable.Reverse(scene.Items))
                {
                    var (place, shown) = _items.TryGetValue(item.Id, out var now) ? now : (null, true);
                    items.Add((JsonNode)new JsonObject
                    {
                        ["sceneItemId"] = item.Id,
                        ["sourceName"] = item.SourceName,
                        ["sceneItemEnabled"] = item.Enabled,
                        ["shown"] = shown,
                        ["custom"] = place is not null,
                        ["sceneItemTransform"] = (place ?? item.Transform).ToRequestJson(),
                    });
                }
            }

            return new JsonObject { ["canvasWidth"] = 1080, ["canvasHeight"] = 1920, ["wholePicture"] = false, ["items"] = items };
        }
    }
}
