using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsStudioService static timing")]
public sealed class ObsStudioServiceTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    public ObsStudioServiceTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    [Theory]
    [InlineData(FakeObsServer.Obs29Version, FakeObsServer.WebSocket52Version)]
    [InlineData(FakeObsServer.CurrentObsVersion, FakeObsServer.CurrentWebSocketVersion)]
    public async Task InitialLoadReadsScenesItemsInputsVideoAndCapabilities(string obsVersion, string wsVersion)
    {
        await using var server = await FakeObsServer.StartAsync(obsVersion: obsVersion, obsWebSocketVersion: wsVersion, configure: s =>
        {
            s.AddScene("Top");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddInput("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }, "Top");
            s.StudioMode = true;
            s.ProgramScene = "Scene";
            s.PreviewScene = "Top";
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);

        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var state = studio.State;

        Assert.True(state.Connected);
        Assert.Equal(["Top", "Scene"], state.Scenes.Select(s => s.Name).ToArray());
        Assert.Equal("Scene", state.ProgramScene);
        Assert.Equal("Top", state.PreviewScene);
        Assert.True(state.StudioMode);
        Assert.Contains(state.Inputs, i => i.Name == "Camera" && i.SourceKind == ObsSourceKind.Camera);
        Assert.Equal(1920, state.Video?.BaseWidth);
        Assert.Equal(obsVersion, state.Capabilities.ObsVersion);
        Assert.Contains("GetSourceScreenshot", state.Capabilities.AvailableRequests);
    }

    [Fact]
    public async Task AStateListenerThatThrowsIsLoggedAndTheListenersAfterItAreSkipped()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var log = new CaptureLogger<ObsStudioService>();
        using var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), log);
        var later = 0;
        studio.StateChanged += (sender, _) =>
        {
            Assert.Same(studio, sender);
            throw new InvalidOperationException("The page broke.");
        };
        studio.StateChanged += (_, _) => Interlocked.Increment(ref later);

        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        // The refresh the service queued when it was made runs alongside this one (this class waits only a millisecond
        // before a queued refresh). When it started later, it's the one that shows what it read, and this one is dropped,
        // so the listeners hear of it on that refresh's thread, a moment after RefreshAsync returns.
        await EventuallyAsync(() => log.Messages.Any(m => m.StartsWith("Debug: A Studio listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal)));
        Assert.True(studio.State.Connected);
        Assert.Equal(0, Volatile.Read(ref later));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchToSceneAlwaysSetsProgramAndPreservesPreviewInStudioMode(bool studioMode)
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => { s.AddScene("BRB"); s.StudioMode = studioMode; s.PreviewScene = studioMode ? "BRB" : null; });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await studio.SwitchToSceneAsync("BRB", TestContext.Current.CancellationToken);

        Assert.Equal("BRB", studio.State.ProgramScene);
        Assert.Equal(studioMode ? "BRB" : null, studio.State.PreviewScene);
        Assert.Contains("SetCurrentProgramScene", server.RequestTypes);
        Assert.DoesNotContain("SetCurrentPreviewScene", server.RequestTypes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClickingOutputSceneAgainShowsReusableBlankWithoutChangingPreview(bool studioMode)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync(configure: s => { s.AddScene("Other"); s.StudioMode = studioMode; s.PreviewScene = studioMode ? "Other" : null; });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);

        await studio.ToggleOutputSceneAsync("Scene", ct);
        var blank = Assert.IsType<string>(settings.Current.BlankSceneName);
        Assert.Equal(blank, server.ProgramScene);
        Assert.Equal(studioMode ? "Other" : null, server.PreviewScene);
        await studio.RefreshAsync(ct);
        Assert.DoesNotContain(studio.State.Scenes, scene => scene.Name == blank);
        Assert.Null(studio.State.Selected);

        await studio.ToggleOutputSceneAsync("Other", ct);
        await studio.ToggleOutputSceneAsync("Other", ct);
        Assert.Equal(blank, server.ProgramScene);
        Assert.Single(server.Scenes, scene => scene.Name == blank);
        Assert.Single(server.RequestTypes, type => type == "CreateScene");
        Assert.DoesNotContain("SetCurrentPreviewScene", server.RequestTypes);
    }

    [Fact]
    public async Task ModifiedBlankSceneIsNotReusedOrHidden()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);
        await studio.ToggleOutputSceneAsync("Scene", ct);
        var blank = settings.Current.BlankSceneName!;
        server.AddInput("Camera", "dshow_input", new JsonObject(), blank);
        await studio.ToggleOutputSceneAsync("Scene", ct);
        await studio.RefreshAsync(ct);
        Assert.Contains(studio.State.Scenes, scene => scene.Name == blank);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ToggleOutputSceneAsync("Scene", ct));
        Assert.Contains("no longer empty", error.Message);
        Assert.Equal("Scene", server.ProgramScene);
        Assert.Single(server.Scenes, scene => scene.Name == blank);
    }

    [Fact]
    public async Task FailedBlankSwitchDoesNotClaimOutputChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(ct);
        server.FailRequestType = "SetCurrentProgramScene";

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.ToggleOutputSceneAsync("Scene", ct));
        Assert.Equal("Scene", server.ProgramScene);
        Assert.Equal("Scene", studio.State.ProgramScene);
    }

    [Fact]
    public async Task ConcurrentClicksAreSerializedAndReuseTheBlankScene()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);

        await Task.WhenAll(studio.ToggleOutputSceneAsync("Scene", ct), studio.ToggleOutputSceneAsync("Scene", ct));

        Assert.Equal("Scene", server.ProgramScene);
        Assert.Single(server.Scenes, scene => scene.Name == settings.Current.BlankSceneName);
        Assert.Single(server.RequestTypes, type => type == "CreateScene");
    }

    [Fact]
    public async Task DisconnectedClickDoesNotCreateOrClaimABlankScene()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);
        await controller.DisconnectAsync();

        await Assert.ThrowsAsync<ObsException>(() => studio.ToggleOutputSceneAsync("Scene", ct));
        Assert.Null(settings.Current.BlankSceneName);
        Assert.Single(server.Scenes);
    }

    [Fact]
    public async Task BlankSceneIsReusedAfterStudioServiceRestarts()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using (var first = CreateStudio(controller, settings))
        {
            await first.RefreshAsync(ct);
            await first.ToggleOutputSceneAsync("Scene", ct);
            await first.ToggleOutputSceneAsync("Scene", ct);
        }

        using var second = CreateStudio(controller, settings);
        await second.RefreshAsync(ct);
        await second.ToggleOutputSceneAsync("Scene", ct);
        Assert.Equal(settings.Current.BlankSceneName, server.ProgramScene);
        Assert.Single(server.RequestTypes, type => type == "CreateScene");
    }

    [Fact]
    public async Task InvalidStoredBlankNameDoesNotHideOrReuseUserScene()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        settings.Current.BlankSceneName = "Other";
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);
        Assert.Contains(studio.State.Scenes, scene => scene.Name == "Other");

        await studio.ToggleOutputSceneAsync("Scene", ct);
        Assert.NotEqual("Other", server.ProgramScene);
        Assert.Contains(server.Scenes, scene => scene.Name == "Other");
    }

    [Fact]
    public async Task CannotVerifyBlankDoesNotChangeOutput()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(ct);
        server.FailRequestType = "GetSceneItemList";

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.ToggleOutputSceneAsync("Scene", ct));
        Assert.Equal("Scene", server.ProgramScene);
        Assert.Equal("Scene", studio.State.ProgramScene);
    }

    [Fact]
    public async Task BlankWithEffectsIsNotReusedOrHidden()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new TestSettings();
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller, settings);
        await studio.RefreshAsync(ct);
        await studio.ToggleOutputSceneAsync("Scene", ct);
        var blank = settings.Current.BlankSceneName!;
        server.Scenes.Single(s => s.Name == blank).Filters.Add(new FakeObsServer.FakeFilter("Effect", "effect", new JsonObject()));
        await studio.ToggleOutputSceneAsync("Scene", ct);
        await studio.RefreshAsync(ct);
        Assert.Contains(studio.State.Scenes, scene => scene.Name == blank);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ToggleOutputSceneAsync("Scene", ct));
        Assert.Contains("has effects", error.Message);
        Assert.Equal("Scene", server.ProgramScene);
    }

    [Fact]
    public async Task Scene_transitions_can_be_read_and_changed_before_a_take()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.TransitionNames = ["Cut", "Fade", "Stinger"];
            s.CurrentTransitionName = "Fade";
            s.CurrentTransitionDuration = 425;
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var transitions = await studio.GetSceneTransitionsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("Fade", 425), (transitions.CurrentName, transitions.CurrentDurationMs));
        Assert.Equal(["Cut", "Fade", "Stinger"], transitions.Transitions.Select(item => item.Name).ToArray());
        Assert.Contains("GetCurrentSceneTransition", server.RequestTypes);
        Assert.False(server.Payload("GetSceneTransitionList").TryGetProperty("currentSceneTransitionDuration", out _));

        await studio.SetSceneTransitionAsync("Fade", 650, TestContext.Current.CancellationToken);

        Assert.Equal(("Fade", 650), (server.CurrentTransitionName, server.CurrentTransitionDuration));
        Assert.Equal("Fade", server.Payload("SetCurrentSceneTransition").GetProperty("transitionName").GetString());
        Assert.Equal(650, server.Payload("SetCurrentSceneTransitionDuration").GetProperty("transitionDuration").GetInt32());
    }

    [Fact]
    public async Task Fixed_scene_transition_reports_no_duration()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.CurrentTransitionName = "Cut";
            s.CurrentTransitionDuration = 425;
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var transitions = await studio.GetSceneTransitionsAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Cut", transitions.CurrentName);
        Assert.Null(transitions.CurrentDurationMs);
    }

    [Theory]
    [InlineData(int.MinValue, 50)]
    [InlineData(0, 50)]
    [InlineData(49, 50)]
    [InlineData(20_001, 20_000)]
    [InlineData(int.MaxValue, 20_000)]
    public async Task Scene_transition_duration_is_limited_to_the_OBS_range(int requested, int expected)
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        await studio.SetSceneTransitionAsync("Fade", requested, TestContext.Current.CancellationToken);

        Assert.Equal(expected, server.Payload("SetCurrentSceneTransitionDuration").GetProperty("transitionDuration").GetInt32());
        Assert.Equal(expected, server.CurrentTransitionDuration);
    }

    [Fact]
    public async Task Scene_transition_duration_is_zero_when_current_transition_request_is_unavailable()
    {
        await using var server = await FakeObsServer.StartAsync(
            availableRequests: FakeObsServer.AllRequestTypes.Where(type => type != "GetCurrentSceneTransition").ToArray());
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var transitions = await studio.GetSceneTransitionsAsync(TestContext.Current.CancellationToken);

        Assert.Null(transitions.CurrentDurationMs);
        Assert.DoesNotContain("GetCurrentSceneTransition", server.RequestTypes);
    }

    [Fact]
    public async Task Scene_transitions_are_empty_when_the_engine_does_not_offer_them()
    {
        await using var server = await FakeObsServer.StartAsync(
            availableRequests: FakeObsServer.AllRequestTypes.Where(type => type != "GetSceneTransitionList").ToArray());
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ObsSceneTransitionState.Empty, await studio.GetSceneTransitionsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SceneCrudAndRestoreRoundTripsItemsAndTransforms()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Spare");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Spare");
            s.Scenes.Single(x => x.Name == "Spare").Items[0].Locked = true;
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal("New", await studio.AddSceneAsync("New", includeOverlay: false, TestContext.Current.CancellationToken));
        await studio.RenameSceneAsync("New", "Renamed", TestContext.Current.CancellationToken);
        Assert.Equal("Copy", await studio.DuplicateSceneAsync("Spare", "Copy", TestContext.Current.CancellationToken));
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains(studio.State.Scenes, s => s.Name == "Copy" && s.Contains("Camera"));

        var recipe = await studio.RemoveSceneAsync("Spare", TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(studio.State.Scenes, s => s.Name == "Spare");

        await studio.RestoreSceneAsync(recipe, TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var restored = Assert.Single(studio.State.Scenes, s => s.Name == "Spare");
        Assert.Contains(restored.Items, i => i.SourceName == "Camera" && i.Locked);
    }

    [Fact]
    public async Task ItemOperationsAndRestoreRecreateDestroyedInput()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var item = studio.State.Scenes.Single().Items.Single();

        await studio.SetItemEnabledAsync("Scene", item.Id, false, TestContext.Current.CancellationToken);
        await studio.SetItemLockedAsync("Scene", item.Id, true, TestContext.Current.CancellationToken);
        var oldTransform = await studio.ApplyLayoutAsync("Scene", item.Id, ObsLayoutPreset.CameraSmallBottomRight, TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(studio.State.Scenes.Single().Items.Single().Enabled);
        Assert.True(studio.State.Scenes.Single().Items.Single().Locked);
        Assert.Equal(1280, oldTransform.SourceWidth);

        var recipe = await studio.RemoveItemAsync("Scene", item.Id, TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Camera", server.Inputs.Keys);
        Assert.NotNull(recipe.Input);

        var newId = await studio.RestoreItemAsync(recipe, TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(newId > 0);
        Assert.Contains("Camera", server.Inputs.Keys);
        Assert.Contains(studio.State.Scenes.Single().Items, i => i.SourceName == "Camera");
    }

    [Fact]
    public async Task EngineSessionStartsWithEveryCameraOffButKeepsALaterManualChoice()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Other");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddSceneItem("Other", "Camera");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);

        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.All(server.Scenes.SelectMany(scene => scene.Items).Where(item => item.SourceName == "Camera"), item => Assert.False(item.Enabled));
        Assert.All(studio.State.Scenes.SelectMany(scene => scene.Items).Where(item => item.SourceName == "Camera"), item => Assert.False(item.Enabled));
        Assert.Null(studio.State.CameraProblem);

        var main = server.Scenes.Single(scene => scene.Name == "Scene").Items.Single(item => item.SourceName == "Camera");
        await studio.SetItemEnabledAsync("Scene", main.Id, true, TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(studio.State.FindScene("Scene")!.Items.Single(item => item.SourceName == "Camera").Enabled);
    }

    [Theory]
    [InlineData(ObsNewSourceType.Camera, "dshow_input", "video_device_id")]
    [InlineData(ObsNewSourceType.Screen, "monitor_capture", "monitor_id")]
    [InlineData(ObsNewSourceType.Window, "window_capture", "window")]
    [InlineData(ObsNewSourceType.Game, "game_capture", "capture_mode")]
    [InlineData(ObsNewSourceType.Picture, "image_source", "file")]
    [InlineData(ObsNewSourceType.Video, "ffmpeg_source", "local_file")]
    [InlineData(ObsNewSourceType.Text, "text_gdiplus_v3", "text")]
    [InlineData(ObsNewSourceType.WebPage, "browser_source", "url")]
    [InlineData(ObsNewSourceType.Microphone, "wasapi_input_capture", "device_id")]
    [InlineData(ObsNewSourceType.DesktopAudio, "wasapi_output_capture", "device_id")]
    [InlineData(ObsNewSourceType.AppAudio, "wasapi_process_output_capture", "window")]
    public async Task AddSourceCreatesExpectedInputSettingsAndPlacement(ObsNewSourceType type, string kind, string settingsKey)
    {
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var source = NewSource(type) with { AddToAllScenes = true };

        var id = await studio.AddSourceAsync("Scene", source, cancellationToken: TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(id > 0);
        var input = Assert.IsType<FakeObsServer.FakeInput>(server.Inputs[source.Name]);
        Assert.Equal(kind, input.Kind);
        Assert.True(input.Settings.ContainsKey(settingsKey), settingsKey);
        if (ObsSources.DefaultPlacement(type) is not null) Assert.Contains("SetSceneItemTransform", server.RequestTypes);
        Assert.Contains(server.Scenes.Single(s => s.Name == "Other").Items, i => i.SourceName == source.Name);
    }

    [Fact]
    public async Task AddToEverySceneCopiesThePlacementAndShowsCopiesOnlyOncePlaced()
    {
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var source = NewSource(ObsNewSourceType.Camera) with { AddToAllScenes = true, Placement = ObsLayoutPreset.CameraSmallBottomRight };

        await studio.AddSourceAsync("Scene", source, cancellationToken: TestContext.Current.CancellationToken);

        var main = server.Scenes.Single(s => s.Name == "Scene").Items.Single(i => i.SourceName == source.Name);
        var copy = server.Scenes.Single(s => s.Name == "Other").Items.Single(i => i.SourceName == source.Name);
        Assert.True(main.Enabled);
        Assert.True(copy.Enabled);
        Assert.True(main.Transform["positionX"]!.GetValue<double>() > 0);
        Assert.Equal(main.Transform["positionX"]!.GetValue<double>(), copy.Transform["positionX"]!.GetValue<double>());
        Assert.Equal(main.Transform["positionY"]!.GetValue<double>(), copy.Transform["positionY"]!.GetValue<double>());
        Assert.Equal(main.Transform["scaleX"]!.GetValue<double>(), copy.Transform["scaleX"]!.GetValue<double>());
        var created = server.Payloads("CreateInput").Concat(server.Payloads("CreateSceneItem")).ToArray();
        Assert.Equal(2, created.Length);
        Assert.All(created, p => Assert.False(p.GetProperty("sceneItemEnabled").GetBoolean()));
    }

    [Fact]
    public async Task ACameraCanBeAddedOffInEverySceneWithoutShowingInBetween()
    {
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();
        var source = NewSource(ObsNewSourceType.Camera) with { AddToAllScenes = true, Enabled = false };

        await studio.AddSourceAsync("Scene", source, cancellationToken: TestContext.Current.CancellationToken);

        Assert.All(server.Scenes.SelectMany(scene => scene.Items).Where(item => item.SourceName == source.Name), item => Assert.False(item.Enabled));
        Assert.Empty(server.Payloads("SetSceneItemEnabled"));
    }

    [Fact]
    public async Task AddAudioToEverySceneSkipsPlacement()
    {
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await studio.AddSourceAsync("Scene", NewSource(ObsNewSourceType.Microphone) with { AddToAllScenes = true }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.DoesNotContain("SetSceneItemTransform", server.RequestTypes);
        var shared = Assert.Single(server.Payloads("CreateSceneItem"));
        Assert.True(shared.GetProperty("sceneItemEnabled").GetBoolean());
    }

    [Fact]
    public async Task DeviceChoiceDraftCanBeCancelled()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var (items, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        Assert.NotEmpty(items);
        var created = Assert.IsType<ObsSourceDraft>(draft);
        Assert.Contains(created.InputName, server.Inputs.Keys);

        await studio.CancelDraftAsync(created, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(created.InputName, server.Inputs.Keys);
    }

    [Fact]
    public async Task FinishingADraftKeepsItsItemAndRenamesItOnceShown()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var (items, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        var created = Assert.IsType<ObsSourceDraft>(draft);
        var again = await studio.ListDeviceChoicesAsync(ObsNewSourceType.Camera, created.InputName, TestContext.Current.CancellationToken);
        Assert.Equal(items.Select(i => i.Value), again.Select(i => i.Value));
        server.ClearRequests();

        var id = await studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Camera, "Face cam", DeviceValue: items[0].Value), created, TestContext.Current.CancellationToken);

        Assert.Equal(created.SceneItemId, id);
        Assert.DoesNotContain(created.InputName, server.Inputs.Keys);
        Assert.Equal(items[0].Value, server.Inputs["Face cam"].Settings["video_device_id"]!.GetValue<string>());
        Assert.True(server.Scenes.Single().Items.Single(i => i.Id == id).Enabled);
        Assert.DoesNotContain("CreateInput", server.RequestTypes);
        var order = server.RequestTypes.ToList();
        Assert.True(order.IndexOf("SetSceneItemEnabled") < order.IndexOf("SetInputName"));
    }

    [Fact]
    public async Task ADraftThatFailsToFinishCanStillBeCancelled()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var (items, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        var created = Assert.IsType<ObsSourceDraft>(draft);
        server.FailRequestType = "SetInputName";

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Camera, "Face cam", DeviceValue: items[0].Value), created, TestContext.Current.CancellationToken));
        server.FailRequestType = null;
        await studio.CancelDraftAsync(created, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(created.InputName, server.Inputs.Keys);
        Assert.DoesNotContain("Face cam", server.Inputs.Keys);
        Assert.DoesNotContain(server.Scenes.Single().Items, i => i.Id == created.SceneItemId);
    }

    [Fact]
    public async Task TheWizardsHelperIsHiddenAndNeverCheckedForACamera()
    {
        // The helper exists only to read OBS's camera list, so it has no camera on purpose. It mustn't show up as one of
        // hers with a "camera not found" note.
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var (_, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        var created = Assert.IsType<ObsSourceDraft>(draft);
        server.ClearRequests();
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await studio.CheckCamerasAsync(force: true, TestContext.Current.CancellationToken);

        Assert.True(studio.State.IsDraft(created.InputName));
        var scene = studio.State.FindScene("Scene")!;
        Assert.Contains(scene.Items, i => i.SourceName == created.InputName);
        Assert.DoesNotContain(studio.State.ItemsShown(scene), i => i.SourceName == created.InputName);
        Assert.DoesNotContain(created.InputName, studio.State.MissingCameras);
        Assert.DoesNotContain(server.Payloads("GetInputPropertiesListPropertyItems"), p => p.GetProperty("inputName").GetString() == created.InputName);

        await studio.CancelDraftAsync(created, TestContext.Current.CancellationToken);

        Assert.Empty(studio.State.Drafts);
        Assert.DoesNotContain(created.InputName, server.Inputs.Keys);
    }

    [Fact]
    public async Task OnceAddedTheHelperIsAnOrdinaryCameraThatIsListedAndChecked()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var (_, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        var created = Assert.IsType<ObsSourceDraft>(draft);

        // "absent" is a camera OBS can't find, so the check has something to say once the camera is hers.
        await studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Camera, "Face cam", DeviceValue: "absent"), created, TestContext.Current.CancellationToken);
        Assert.Empty(studio.State.Drafts);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await studio.CheckCamerasAsync(force: true, TestContext.Current.CancellationToken);

        Assert.Contains(studio.State.ItemsShown(studio.State.FindScene("Scene")!), i => i.SourceName == "Face cam");
        await EventuallyAsync(() => studio.State.MissingCameras.Contains("Face cam"));

        // Cancelling afterwards (a closing window can do that) leaves her camera alone.
        server.ClearRequests();
        await studio.CancelDraftAsync(created, TestContext.Current.CancellationToken);
        Assert.Contains("Face cam", server.Inputs.Keys);
        Assert.DoesNotContain("RemoveInput", server.RequestTypes);
    }

    [Fact]
    public async Task AfterObsSwitchesToOtherScenesAnOldHelperNameIsLeftAlone()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var (items, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Camera, "Scene", TestContext.Current.CancellationToken);
        var created = Assert.IsType<ObsSourceDraft>(draft);
        Assert.True(studio.State.IsDraft(created.InputName));

        // In the other set of scenes a source with that name is one of hers (here: the same input, still in the fake).
        await server.EmitEventAsync("CurrentSceneCollectionChanged", new JsonObject { ["sceneCollectionName"] = "Other" }, ObsEventSubscriptions.Config);
        await EventuallyAsync(() => studio.State.Drafts.Count == 0);
        server.ClearRequests();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Camera, "Face cam", DeviceValue: items[0].Value), created, TestContext.Current.CancellationToken));
        Assert.Contains("try again", error.Message, StringComparison.Ordinal);
        await studio.CancelDraftAsync(created, TestContext.Current.CancellationToken);

        Assert.Contains(created.InputName, server.Inputs.Keys);
        Assert.DoesNotContain("RemoveInput", server.RequestTypes);
        Assert.DoesNotContain("SetInputName", server.RequestTypes);
        Assert.DoesNotContain("SetInputSettings", server.RequestTypes);
        Assert.DoesNotContain("SetSceneItemEnabled", server.RequestTypes);
    }

    [Fact]
    public async Task OverlayAddsOnlyMissingScenesAndCameraDetectionUsesDeviceList()
    {
        await using var server = await FakeObsServer.StartAsync(overlay: true, configure: s =>
        {
            s.AddScene("MissingOverlay");
            s.AddInput("Missing Camera", "dshow_input", new JsonObject { ["video_device_id"] = "absent" }, "Scene");
            s.AddInput("Good Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var added = await studio.AddOverlayToScenesAsync(cancellationToken: TestContext.Current.CancellationToken);
        await studio.CheckCamerasAsync(force: true, TestContext.Current.CancellationToken);

        Assert.Equal(1, added.Added);
        Assert.Empty(added.Failed);
        // A check the refresh started may already be asking about the cameras, so the forced check can return before
        // that answer lands.
        await EventuallyAsync(() => studio.State.MissingCameras.Contains("Missing Camera"));
        Assert.DoesNotContain("Good Camera", studio.State.MissingCameras);
    }

    [Fact]
    public async Task TheOverlayIsInNewDuplicatedAndRenamedScenesSoOnStreamSoundsKeepPlaying()
    {
        await using var server = await FakeObsServer.StartAsync(overlay: true, configure: s =>
        {
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddSceneItem("Scene", FakeObsServer.OverlayName);
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        await studio.AddSceneAsync("Fresh", includeOverlay: true, TestContext.Current.CancellationToken);
        await studio.DuplicateSceneAsync("Scene", "Copy", TestContext.Current.CancellationToken);
        await studio.RenameSceneAsync("Fresh", "Renamed", TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(studio.State.ScenesMissingOverlay);
        Assert.Contains(studio.State.Scenes, s => s.Name == "Renamed" && s.Contains(FakeObsServer.OverlayName));
        Assert.Contains(studio.State.Scenes, s => s.Name == "Copy" && s.Contains(FakeObsServer.OverlayName));
    }

    [Theory]
    [InlineData(FakeObsServer.Obs29Version, FakeObsServer.WebSocket52Version)]
    [InlineData(FakeObsServer.CurrentObsVersion, FakeObsServer.CurrentWebSocketVersion)]
    public async Task RefreshFindsAMissingCameraByItselfAndCheckingAgainSeesItFixedInObs(string obsVersion, string wsVersion)
    {
        await using var server = await FakeObsServer.StartAsync(obsVersion: obsVersion, obsWebSocketVersion: wsVersion, configure: s =>
        {
            s.AddInput("Video Capture Device 2", "dshow_input", new JsonObject { ["video_device_id"] = "absent" }, "Scene");
            s.AddInput("Good Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);

        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => studio.State.MissingCameras.Contains("Video Capture Device 2"));
        Assert.DoesNotContain("Good Camera", studio.State.MissingCameras);

        // Good cameras are checked once per connection, so checking again only asks about the missing one.
        server.ClearRequests();
        await studio.CheckCamerasAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(server.Payloads("GetInputPropertiesListPropertyItems"), p => p.GetProperty("inputName").GetString() == "Good Camera");

        // Fixed in OBS itself, which OBS 29 doesn't announce: the next check notices. (A check started by the refresh
        // may still be running and skip it once, so keep checking for a moment.)
        server.SetInputSettingQuietly("Video Capture Device 2", "video_device_id", "device-1");
        for (var i = 0; i < 100 && studio.State.MissingCameras.Count > 0; i++)
        {
            await studio.CheckCamerasAsync(cancellationToken: TestContext.Current.CancellationToken);
            if (studio.State.MissingCameras.Count > 0) await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Empty(studio.State.MissingCameras);
    }

    [Fact]
    public async Task NewerObsSaysWhenACameraIsFixedThereSoTheNoteClearsByItself()
    {
        // OBS 30.1 and newer (obs-websocket 5.4+) announce changes made in a source's settings window in OBS.
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddInput("Video Capture Device 2", "dshow_input", new JsonObject { ["video_device_id"] = "absent" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => studio.State.MissingCameras.Contains("Video Capture Device 2"));

        server.SetInputSettingQuietly("Video Capture Device 2", "video_device_id", "device-1");
        await server.EmitEventAsync(
            "InputSettingsChanged",
            new JsonObject { ["inputName"] = "Video Capture Device 2", ["inputSettings"] = new JsonObject { ["video_device_id"] = "device-1" } },
            ObsEventSubscriptions.Inputs);

        await EventuallyAsync(() => studio.State.MissingCameras.Count == 0);
    }

    [Fact]
    public async Task ACameraFixedInObsWhileItIsBeingCheckedIsCheckedAgainSoTheOldAnswerDoesNotStick()
    {
        // OBS can announce the fix while its answer to a check from just before the fix is still on its way.
        await using var server = await FakeObsServer.StartCurrentAsync(s => s.AddInput("Video Capture Device 2", "dshow_input", new JsonObject { ["video_device_id"] = "absent" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => studio.State.MissingCameras.Contains("Video Capture Device 2"));

        using var hold = server.HoldNextBatch("GetInputPropertiesListPropertyItems");
        var checks = new List<Task>();
        for (var i = 0; i < 100 && !hold.Held.IsCompleted; i++)
        {
            checks.Add(studio.CheckCamerasAsync(cancellationToken: TestContext.Current.CancellationToken));
            await Task.WhenAny(hold.Held, Task.Delay(20, TestContext.Current.CancellationToken));
        }

        Assert.True(hold.Held.IsCompleted);
        server.SetInputSettingQuietly("Video Capture Device 2", "video_device_id", "device-1");
        await server.EmitEventAsync(
            "InputSettingsChanged",
            new JsonObject { ["inputName"] = "Video Capture Device 2", ["inputSettings"] = new JsonObject { ["video_device_id"] = "device-1" } },
            ObsEventSubscriptions.Inputs);

        // Time for anything the announcement set off to run while the old answer is still held back.
        await Task.Delay(200, TestContext.Current.CancellationToken);
        hold.Release();
        await Task.WhenAll(checks);

        await EventuallyAsync(() => studio.State.MissingCameras.Count == 0);
    }

    [Fact]
    public async Task TransformWatchLeasesHighVolumeEventsAndEventPatchesState()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var item = studio.State.Scenes.Single().Items.Single();

        using (studio.WatchTransforms())
        {
            await EventuallyAsync(() => server.Identifies.Last() == (ObsEventSubscriptions.Default | ObsEventSubscriptions.SceneItemTransformChanged));
            var transform = new JsonObject { ["positionX"] = 20, ["positionY"] = 10, ["sourceWidth"] = 100, ["sourceHeight"] = 100, ["scaleX"] = 1, ["scaleY"] = 1 };
            server.Scenes.Single().Items.Single().Transform = transform.DeepClone().AsObject();
            await server.EmitEventAsync("SceneItemTransformChanged", new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = item.Id, ["sceneItemTransform"] = transform }, ObsEventSubscriptions.SceneItemTransformChanged);
            await EventuallyAsync(() => studio.State.Scenes.Single().Items.Single().Transform.PositionX == 20);
        }

        await EventuallyAsync(() => server.Identifies.Last() == ObsEventSubscriptions.Default);
    }

    [Fact]
    public async Task WatchingTransformsReadsMovesMadeInObsWhileNothingWasWatching()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Picture", "image_source", new JsonObject { ["file"] = "C:\\picture.png" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(300, studio.State.Scenes.Single().Items.Single().Transform.PositionX);

        // Moved in OBS while Stream Studio wasn't listening for moves, so OBS didn't say.
        var moved = server.Scenes.Single().Items.Single().Transform.DeepClone().AsObject();
        moved["positionX"] = 300;
        server.Scenes.Single().Items.Single().Transform = moved;

        using (studio.WatchTransforms())
        {
            await EventuallyAsync(() => studio.State.Scenes.Single().Items.Single().Transform.PositionX == 300);
        }
    }

    [Theory]
    [InlineData("CurrentProgramSceneChanged")]
    [InlineData("StudioModeStateChanged")]
    [InlineData("SceneItemEnableStateChanged")]
    [InlineData("SceneItemLockStateChanged")]
    public async Task LowVolumeEventsPatchStateImmediately(string eventType)
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => { s.AddScene("Other"); s.AddInput("Camera", "dshow_input", new JsonObject(), "Scene"); });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var itemId = studio.State.Scenes.Single(s => s.Name == "Scene").Items.Single().Id;

        var data = eventType switch
        {
            "CurrentProgramSceneChanged" => ProgramData(server),
            "CurrentPreviewSceneChanged" => PreviewData(server),
            "StudioModeStateChanged" => StudioModeData(server),
            "SceneItemEnableStateChanged" => EnableData(server),
            _ => new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = itemId, ["sceneItemLocked"] = true },
        };
        if (eventType == "SceneItemLockStateChanged") server.Scenes.Single(s => s.Name == "Scene").Items.Single().Locked = true;
        await server.EmitEventAsync(eventType, data, ObsEventSubscriptions.Scenes | ObsEventSubscriptions.SceneItems);

        await EventuallyAsync(() => eventType switch
        {
            "CurrentProgramSceneChanged" => studio.State.ProgramScene == "Other",
            "CurrentPreviewSceneChanged" => studio.State.PreviewScene == "Other",
            "StudioModeStateChanged" => studio.State.StudioMode,
            "SceneItemEnableStateChanged" => !studio.State.Scenes.Single(s => s.Name == "Scene").Items.Single().Enabled,
            _ => studio.State.Scenes.Single(s => s.Name == "Scene").Items.Single().Locked,
        });

        static JsonObject ProgramData(FakeObsServer server) { server.ProgramScene = "Other"; return new JsonObject { ["sceneName"] = "Other" }; }
        static JsonObject PreviewData(FakeObsServer server) { server.StudioMode = true; server.PreviewScene = "Other"; return new JsonObject { ["sceneName"] = "Other" }; }
        static JsonObject StudioModeData(FakeObsServer server) { server.StudioMode = true; return new JsonObject { ["studioModeEnabled"] = true }; }
        static JsonObject EnableData(FakeObsServer server) { server.Scenes.Single(s => s.Name == "Scene").Items.Single().Enabled = false; return new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = server.Scenes.Single(s => s.Name == "Scene").Items.Single().Id, ["sceneItemEnabled"] = false }; }
    }

    [Theory]
    [InlineData("GetSceneList")]
    [InlineData("GetSceneItemList")]
    public async Task ChangesOBSAnnouncesWhileARefreshIsReadingArentLost(string lateRequest)
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => { s.AddScene("Other"); s.AddInput("Picture", "image_source", new JsonObject(), "Scene"); });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);

        // The first refresh reads OBS, but OBS answers late: after it announced a scene switch and a hidden source.
        using var hold = server.HoldNextBatch(lateRequest);
        using var studio = CreateStudio(controller);
        await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var item = server.Scenes.Single(s => s.Name == "Scene").Items.Single();
        server.ProgramScene = "Other";
        item.Enabled = false;
        await server.EmitEventAsync("CurrentProgramSceneChanged", new JsonObject { ["sceneName"] = "Other" }, ObsEventSubscriptions.Scenes);
        await server.EmitEventAsync("SceneItemEnableStateChanged", new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = item.Id, ["sceneItemEnabled"] = false }, ObsEventSubscriptions.SceneItems);
        await EventuallyAsync(() => studio.State.ProgramScene == "Other");

        hold.Release();
        await EventuallyAsync(() => !studio.State.Loading);

        Assert.Equal("Other", studio.State.ProgramScene);
        Assert.False(studio.State.Scenes.Single(s => s.Name == "Scene").Items.Single().Enabled);
    }

    [Fact]
    public async Task OBS_repeating_what_the_studio_already_shows_announces_no_change()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Picture", "image_source", new JsonObject(), "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        var changes = 0;
        studio.StateChanged += (_, _) => Interlocked.Increment(ref changes);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        // The studio also reads OBS by itself once it's connected; that look is over first (whenever its debounce lets it run).
        await QuietAsync(() => Volatile.Read(ref changes), TimeSpan.FromMilliseconds(300));
        var item = studio.State.Scenes.Single().Items.Single();
        var before = Volatile.Read(ref changes);

        // The picture is already shown, so only the lock is news. Events arrive in order, so the first is done once the lock shows.
        await server.EmitEventAsync("SceneItemEnableStateChanged", new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = item.Id, ["sceneItemEnabled"] = true }, ObsEventSubscriptions.SceneItems);
        await server.EmitEventAsync("SceneItemLockStateChanged", new JsonObject { ["sceneName"] = "Scene", ["sceneItemId"] = item.Id, ["sceneItemLocked"] = true }, ObsEventSubscriptions.SceneItems);
        await EventuallyAsync(() => studio.State.Scenes.Single().Items.Single().Locked);

        Assert.Equal(before + 1, Volatile.Read(ref changes));
    }

    /// <summary>Waits until <paramref name="count"/> has stayed the same for <paramref name="quiet"/> (5 seconds at most).</summary>
    private static async Task QuietAsync(Func<int> count, TimeSpan quiet)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var last = count();
        var stillSince = watch.Elapsed;
        while (watch.Elapsed - stillSince < quiet && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            var now = count();
            if (now != last)
            {
                last = now;
                stillSince = watch.Elapsed;
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MovesMadeWhileARefreshIsReadingArentPutBack(int count)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Picture", "image_source", new JsonObject(), "Scene");
            s.AddInput("Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Live" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await EventuallyAsync(() => !studio.State.Loading && studio.State.FindScene("Scene") is not null);
        var moved = studio.State.FindScene("Scene")!.Items.Take(count).ToArray();
        double X(int id) => studio.State.FindScene("Scene")!.Items.Single(i => i.Id == id).Transform.PositionX;

        // A refresh reads the scene before the move, but OBS's answer arrives after the move was made. Nothing is
        // watching moves, so OBS doesn't announce it either.
        Task refresh;
        using (var hold = server.HoldNextBatch("GetSceneItemList", answerOthersMeanwhile: true))
        {
            refresh = studio.RefreshAsync(ct);
            await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await studio.SetTransformsAsync("Scene", moved.Select(i => new ObsItemTransform(i.Id, i.Transform with { PositionX = 300 })).ToArray(), ct);
            Assert.All(moved, i => Assert.Equal(300, X(i.Id)));
        }

        await refresh.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.All(moved, i => Assert.Equal(300, X(i.Id)));
    }

    [Theory]
    [InlineData("GetSceneItemList")] // The refresh read the old order.
    [InlineData("GetSceneList")] // It started before the new order was made, but read the new one.
    public async Task NewOrderMadeWhileARefreshIsReadingIsntUndoneOrShuffled(string heldRequest)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            foreach (var name in new[] { "Picture", "Title", "Logo", "Frame" }) s.AddInput(name, "image_source", new JsonObject(), "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await EventuallyAsync(() => !studio.State.Loading && studio.State.FindScene("Scene") is { Items.Count: 4 });
        int[] BottomUp() => studio.State.FindScene("Scene")!.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();
        var ids = BottomUp();

        // Made twice, the moves for this order end up somewhere else, so it has to be kept as an order.
        int[] wanted = [ids[1], ids[3], ids[2], ids[0]];

        // The refresh after the new order would hide a wrong one, so it waits until the test is over.
        ObsStudioService.RefreshDebounce = TimeSpan.FromMinutes(1);
        Task refresh;
        using (var hold = server.HoldNextBatch(heldRequest, answerOthersMeanwhile: true))
        {
            refresh = studio.RefreshAsync(ct);
            await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await studio.SetItemOrderAsync("Scene", wanted, ct);
            Assert.Equal(wanted, BottomUp());
        }

        await refresh.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(wanted, BottomUp());
        Assert.Equal(wanted, server.Scenes.Single(s => s.Name == "Scene").Items.OrderBy(i => i.Index).Select(i => i.Id));
    }

    [Theory]
    [InlineData("SceneCreated")]
    [InlineData("SceneRemoved")]
    [InlineData("SceneNameChanged")]
    [InlineData("InputCreated")]
    [InlineData("InputRemoved")]
    [InlineData("InputNameChanged")]
    [InlineData("CurrentSceneCollectionChanged")]
    [InlineData("CurrentProfileChanged")]
    public async Task StructuralEventsTriggerFullRefresh(string eventType)
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        server.AddScene("EventScene");
        await server.EmitEventAsync(eventType, new JsonObject { ["sceneName"] = "EventScene", ["oldSceneName"] = "Old", ["inputName"] = "Input", ["oldInputName"] = "OldInput" }, ObsEventSubscriptions.Scenes | ObsEventSubscriptions.Inputs | ObsEventSubscriptions.Config);
        await EventuallyAsync(() => studio.State.Scenes.Any(s => s.Name == "EventScene"));
    }

    [Theory]
    [InlineData("SceneItemCreated")]
    [InlineData("SceneItemRemoved")]
    [InlineData("SceneItemListReindexed")]
    public async Task SceneItemStructuralEventsTriggerFullRefresh(string eventType)
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        server.AddInput("Event Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Other");
        await server.EmitEventAsync(eventType, new JsonObject { ["sceneName"] = "Other", ["sceneItemId"] = 101 }, ObsEventSubscriptions.SceneItems);
        await EventuallyAsync(() => studio.State.FindScene("Other")?.Contains("Event Camera") == true);
    }

    [Fact]
    public async Task GetInputKindsCachesUntilReconnect()
    {
        await using var server = await FakeObsServer.StartCurrentAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        var first = await studio.GetInputKindsAsync(TestContext.Current.CancellationToken);
        var second = await studio.GetInputKindsAsync(TestContext.Current.CancellationToken);

        Assert.Contains("dshow_input", first);
        Assert.Same(first, second);
        Assert.Equal(1, server.RequestTypes.Count(r => r == "GetInputKindList"));
    }

    [Fact]
    public async Task AddExistingSourceCreatesSceneItemWithoutDuplicatingInput()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Other");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        var itemId = await studio.AddExistingSourceAsync("Other", "Camera", TestContext.Current.CancellationToken);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(itemId > 0);
        Assert.Contains(server.Scenes.Single(s => s.Name == "Other").Items, i => i.SourceName == "Camera");
        Assert.Contains("CreateSceneItem", server.RequestTypes);
        Assert.DoesNotContain("CreateInput", server.RequestTypes);
    }

    [Fact]
    public async Task AddExistingSourceGoesWhereItIsInAnotherSceneAndShowsOncePlaced()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Other");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            var original = s.Scenes.Single(scene => scene.Name == "Scene").Items.Single(i => i.SourceName == "Camera");
            original.Transform["positionX"] = 1500.0;
            original.Transform["positionY"] = 800.0;
            original.Transform["scaleX"] = 0.25;
            original.Transform["scaleY"] = 0.25;
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        var itemId = await studio.AddExistingSourceAsync("Other", "Camera", TestContext.Current.CancellationToken);

        var created = Assert.Single(server.Payloads("CreateSceneItem"));
        Assert.False(created.GetProperty("sceneItemEnabled").GetBoolean());
        var placed = Assert.Single(server.Payloads("SetSceneItemTransform")).GetProperty("sceneItemTransform");
        Assert.Equal(1500.0, placed.GetProperty("positionX").GetDouble());
        Assert.Equal(800.0, placed.GetProperty("positionY").GetDouble());
        Assert.Equal(0.25, placed.GetProperty("scaleX").GetDouble());
        var shown = Assert.Single(server.Payloads("SetSceneItemEnabled"));
        Assert.Equal(itemId, shown.GetProperty("sceneItemId").GetInt32());
        Assert.True(shown.GetProperty("sceneItemEnabled").GetBoolean());
    }

    [Fact]
    public async Task AddExistingCameraCanStayOffAfterItIsPlaced()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Other");
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        var itemId = await studio.AddExistingSourceAsync("Other", "Camera", TestContext.Current.CancellationToken, enabled: false);

        var added = Assert.Single(server.Scenes.Single(scene => scene.Name == "Other").Items, item => item.Id == itemId);
        Assert.False(added.Enabled);
        Assert.Empty(server.Payloads("SetSceneItemEnabled"));
    }

    [Fact]
    public async Task AddExistingAudioIsShownStraightAway()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("Other");
            s.AddInput("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await studio.AddExistingSourceAsync("Other", "Mic", TestContext.Current.CancellationToken);

        var created = Assert.Single(server.Payloads("CreateSceneItem"));
        Assert.True(created.GetProperty("sceneItemEnabled").GetBoolean());
        Assert.Empty(server.Payloads("SetSceneItemTransform"));
    }

    [Fact]
    public async Task NewSourcesGoJustUnderTheOverlaySoStickersStayInFrontOfThem()
    {
        await using var server = await FakeObsServer.StartCurrentAsync(s =>
        {
            s.AddInput("Background", "color_source_v3", new JsonObject(), "Scene");
            s.AddInput(FakeObsServer.OverlayName, "browser_source", new JsonObject { ["url"] = "http://127.0.0.1:17645/overlay?token=fake" }, "Scene");
            s.AddInput("Alerts", "browser_source", new JsonObject { ["url"] = "https://alerts.example/" }, "Scene");
            s.AddScene("Other");
            s.AddSceneItem("Other", FakeObsServer.OverlayName);
            s.AddScene("No overlay");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await studio.AddSourceAsync("Scene", NewSource(ObsNewSourceType.Camera) with { AddToAllScenes = true }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["Background", "Camera", FakeObsServer.OverlayName, "Alerts"], BottomUp(server, "Scene"));
        Assert.Equal(["Camera", FakeObsServer.OverlayName], BottomUp(server, "Other"));
        Assert.Equal(["Camera"], BottomUp(server, "No overlay"));
        Assert.All(server.Scenes.SelectMany(s => s.Items).Where(i => i.SourceName == "Camera"), i => Assert.True(i.Enabled));

        // Shown only once it's under the overlay, so viewers never see it cover the overlay for a moment.
        var log = server.RequestsInOrder;
        foreach (var scene in new[] { "Scene", "Other" })
        {
            Assert.InRange(FirstRequestFor(log, "SetSceneItemIndex", scene), 0, FirstRequestFor(log, "SetSceneItemEnabled", scene) - 1);
        }

        Assert.Equal(-1, FirstRequestFor(log, "SetSceneItemIndex", "No overlay"));
    }

    [Fact]
    public async Task AnExistingSourceAddedToASceneGoesJustUnderTheOverlay()
    {
        await using var server = await FakeObsServer.StartAsync(overlay: true, configure: s =>
        {
            s.AddInput("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddInput("Picture", "image_source", new JsonObject { ["file"] = "C:\\picture.png" });
            s.AddScene("Other");
            s.AddSceneItem("Other", FakeObsServer.OverlayName);
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await studio.AddExistingSourceAsync("Other", "Camera", TestContext.Current.CancellationToken);
        await studio.AddExistingSourceAsync("Other", "Picture", TestContext.Current.CancellationToken);

        Assert.Equal(["Camera", "Picture", FakeObsServer.OverlayName], BottomUp(server, "Other"));
        Assert.All(server.Scenes.Single(s => s.Name == "Other").Items, i => Assert.True(i.Enabled));
        Assert.All(server.Payloads("CreateSceneItem"), p => Assert.False(p.GetProperty("sceneItemEnabled").GetBoolean()));
    }

    private static string[] BottomUp(FakeObsServer server, string sceneName) =>
        server.Scenes.Single(s => s.Name == sceneName).Items.OrderBy(i => i.Index).Select(i => i.SourceName).ToArray();

    private static int FirstRequestFor(IReadOnlyList<(string Type, System.Text.Json.JsonElement Payload)> log, string type, string sceneName)
    {
        for (var i = 0; i < log.Count; i++)
        {
            if (log[i].Type == type && log[i].Payload.TryGetProperty("sceneName", out var scene) && scene.GetString() == sceneName) return i;
        }

        return -1;
    }

    [Fact]
    public async Task OpenSourcePropertiesReturnsFalseWhenUnavailableWithoutSendingRequest()
    {
        var available = FakeObsServer.AllRequestTypes.Where(r => r != "OpenInputPropertiesDialog").ToArray();
        await using var server = await FakeObsServer.StartAsync(availableRequests: available, configure: s => s.AddInput("Camera", "dshow_input", new JsonObject(), "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        Assert.False(await studio.OpenSourcePropertiesAsync("Camera", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("OpenInputPropertiesDialog", server.RequestTypes);
    }

    [Fact]
    public async Task NewDuplicatedAndRestoredScenesCanBePickedStraightAway()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Spare"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var added = await studio.AddSceneAsync("New", includeOverlay: false, TestContext.Current.CancellationToken);
        studio.SelectScene(added);
        Assert.Equal("New", studio.State.SelectedScene);
        Assert.False(studio.State.FollowProgram);

        var duplicated = await studio.DuplicateSceneAsync("Spare", "Copy", TestContext.Current.CancellationToken);
        studio.SelectScene(duplicated);
        Assert.Equal("Copy", studio.State.SelectedScene);

        var recipe = await studio.RemoveSceneAsync("Copy", TestContext.Current.CancellationToken);
        Assert.Null(studio.State.SelectedScene);
        await studio.RestoreSceneAsync(recipe, TestContext.Current.CancellationToken);
        studio.SelectScene("Copy");
        Assert.Equal("Copy", studio.State.SelectedScene);
    }

    [Fact]
    public async Task ARefreshThatReadBeforeASceneWasDeletedNeverBringsItBack()
    {
        var ct = TestContext.Current.CancellationToken;
        ObsStudioService.RefreshDebounce = TimeSpan.FromMinutes(1);
        await using var server = await FakeObsServer.StartAsync(configure: s => { s.AddScene("Spare"); s.AddScene("Copy"); });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(ct);

        Task refresh;
        ObsSceneRecipe recipe;
        using (var hold = server.HoldNextBatch("GetSceneItemList", answerOthersMeanwhile: true))
        {
            refresh = studio.RefreshAsync(ct);
            await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), ct);
            recipe = await studio.RemoveSceneAsync("Copy", ct);
        }

        await refresh.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.DoesNotContain(studio.State.Scenes, s => s.Name == "Copy");

        await studio.RestoreSceneAsync(recipe, ct);
        Assert.Contains(studio.State.Scenes, s => s.Name == "Copy");
        Assert.DoesNotContain(studio.State.Scenes, s => s.Name == "Copy 2");
    }

    [Fact]
    public async Task SelectSceneFallsBackToProgramWhenSceneDisappears()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        studio.SelectScene("Other");
        Assert.Equal("Other", studio.State.SelectedScene);
        server.Scenes.Remove(server.Scenes.Single(s => s.Name == "Other"));
        await server.EmitEventAsync("SceneRemoved", new JsonObject { ["sceneName"] = "Other" }, ObsEventSubscriptions.Scenes);

        await EventuallyAsync(() => studio.State.SelectedScene is null && studio.State.FollowProgram);
    }

    [Fact]
    public async Task GameBlockedIssuesAreKeptOnceAndClearedWhenCaptureWorksAgain()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Game", "game_capture", new JsonObject { ["capture_mode"] = "any_fullscreen" }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();

        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked });
        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked });
        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Other", ["kind"] = ObsSourceIssue.GameBlocked, ["cleared"] = true });
        await EventuallyAsync(() => studio.State.SourceIssues.Count > 0);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        var issue = Assert.Single(studio.State.SourceIssues);
        Assert.Equal(new ObsSourceIssue("Game", ObsSourceIssue.GameBlocked), issue);
        Assert.DoesNotContain("GetInputSettings", server.RequestTypes);

        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.CameraBusy, ["cleared"] = true });
        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked, ["cleared"] = true });

        await EventuallyAsync(() => studio.State.SourceIssues.Count == 0);
    }

    private static ObsStudioService CreateStudio(IObsConnection connection, TestSettings? settings = null) =>
        new(connection, settings ?? new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);

    private static ObsNewSource NewSource(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => new(type, "Camera", DeviceValue: "device-1"),
        ObsNewSourceType.Screen => new(type, "Screen", DeviceValue: "monitor"),
        ObsNewSourceType.Window => new(type, "Window", DeviceValue: "window"),
        ObsNewSourceType.Game => new(type, "Game"),
        ObsNewSourceType.Picture => new(type, "Picture", FilePath: "C:\\picture.png"),
        ObsNewSourceType.Video => new(type, "Video", FilePath: "C:\\video.mp4"),
        ObsNewSourceType.Text => new(type, "Text", Text: new ObsTextStyle("Hello", "Arial", 72, "#FFFFFF", true, 2, "#000000")),
        ObsNewSourceType.WebPage => new(type, "Web", Url: "https://example.com", Width: 800, Height: 600),
        ObsNewSourceType.Microphone => new(type, "Mic", DeviceValue: "default"),
        ObsNewSourceType.DesktopAudio => new(type, "Desktop", DeviceValue: "default"),
        ObsNewSourceType.AppAudio => new(type, "App", DeviceValue: "window"),
        _ => new(type, type.ToString()),
    };

    [Fact]
    public async Task CameraUsersMapEachCameraToTheFirstSourceShowingIt()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Cam A", "dshow_input", new JsonObject { ["video_device_id"] = "HD Webcam:\\\\?\\usb#1" }, "Scene");
            s.AddInput("Cam B", "dshow_input", new JsonObject { ["video_device_id"] = "HD Webcam:\\\\?\\usb#1" }, "Scene");
            s.AddInput("No camera yet", "dshow_input", new JsonObject { ["video_device_id"] = "" }, "Scene");
            s.AddInput("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }, "Scene");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var users = await studio.GetCameraUsersAsync(TestContext.Current.CancellationToken);

        var (device, user) = Assert.Single(users);
        Assert.Equal("HD Webcam:\\\\?\\usb#1", device);
        Assert.Equal("Cam A", user);
    }

    [Theory]
    [InlineData("HD Webcam:\\\\?\\usb#vid_046d", "HD Webcam")]
    [InlineData("Cam#3A Front:\\\\?\\usb#1", "Cam: Front")]
    [InlineData("Studio #221:path", "Studio #1")]
    [InlineData("OBS Virtual Camera", "OBS Virtual Camera")]
    [InlineData("", null)]
    [InlineData(":path-only", null)]
    [InlineData(null, null)]
    public void CameraNameReadsTheNameFromOBSsCameraId(string? deviceId, string? expected) => Assert.Equal(expected, ObsStudioExtensions.CameraName(deviceId));

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.True(condition());
    }
}

[CollectionDefinition("ObsStudioService static timing", DisableParallelization = true)]
public sealed class ObsStudioServiceCollection;
