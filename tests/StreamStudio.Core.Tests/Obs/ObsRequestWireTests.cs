using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tests.Platforms;
using static StreamStudio.Core.Tests.Obs.ObsWire;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>
/// What each feature asks OBS and the built-in engine, request by request: the type, the order, and exactly what each
/// request says, as it arrives. Building the requests a different way in the app must change nothing here.
/// </summary>
[Collection("ObsStudioService static timing")]
public sealed class ObsRequestWireTests : IDisposable
{
    private const string GameWindow = "Speedy Racer:UnityWndClass:racer.exe";
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    // Nothing refreshes by itself during a test, so each step's requests are all there is.
    public ObsRequestWireTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMinutes(10);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMinutes(10);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Her_obs_is_connected_set_up_streamed_to_and_put_back_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("BRB"));
        var secrets = new TestSecrets();
        await using var controller = ObsTestFactory.Controller(server.Port, secrets: secrets);

        Assert.Equal(ObsConnectionState.Connected, (await controller.ConnectAsync(Ct)).State);
        AssertSent(server, """
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            """);

        Assert.True((await controller.SetUpAsync(new ObsSetupOptions(OverlayInAllScenes: true), cancellationToken: Ct)).Success);
        AssertSent(server, """
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetStreamServiceSettings {}
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://127.0.0.1:1935","key":"stream-123?expire=1700000000\u0026sign=fakefakefake","use_auth":false}}
            GetVideoSettings {}
            GetSceneList {}
            GetInputList {}
            CreateInput {"sceneName":"Scene","inputName":"Stream Studio Overlay","inputKind":"browser_source","inputSettings":{"url":"http://127.0.0.1:17645/overlay?token=fake","width":1920,"height":1080,"reroute_audio":true,"shutdown":false,"restart_when_active":false},"sceneItemEnabled":true}
            GetSceneItemId {"sceneName":"Scene","sourceName":"Stream Studio Overlay"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":1,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"Scene","sceneItemId":1,"sceneItemLocked":true}
            GetSceneItemId {"sceneName":"BRB","sourceName":"Stream Studio Overlay"}
            CreateSceneItem {"sceneName":"BRB","sourceName":"Stream Studio Overlay","sceneItemEnabled":true}
            GetSceneItemList {"sceneName":"BRB"}
            SetSceneItemIndex {"sceneName":"BRB","sceneItemId":1,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"BRB","sceneItemId":1,"sceneItemLocked":true}
            SetInputAudioMonitorType {"inputName":"Stream Studio Overlay","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            SetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate","parameterValue":"6000"}
            SetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"ABitrate","parameterValue":"160"}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            """);

        Assert.True((await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: Ct)).Success);
        AssertSent(server, """
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://127.0.0.1:1935","key":"stream-123?expire=1700000000\u0026sign=fakefakefake","use_auth":false}}
            GetVideoSettings {}
            GetSceneList {}
            GetInputList {}
            SetInputSettings {"inputName":"Stream Studio Overlay","inputSettings":{"url":"http://127.0.0.1:17645/overlay?token=fake","width":1920,"height":1080,"reroute_audio":true,"shutdown":false,"restart_when_active":false},"overlay":true}
            GetSceneItemId {"sceneName":"Scene","sourceName":"Stream Studio Overlay"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":1,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"Scene","sceneItemId":1,"sceneItemLocked":true}
            SetInputAudioMonitorType {"inputName":"Stream Studio Overlay","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            SetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate","parameterValue":"6000"}
            SetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"ABitrate","parameterValue":"160"}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            """);

        await controller.StartStreamingAsync(Ct);
        await controller.StopStreamingAsync(Ct);
        Assert.True(await controller.RestoreBackupAsync(Ct));
        AssertSent(server, """
            StartStream {}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            StopStream {}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://localhost:1935/","key":"stream-123?expire=1700000000\u0026sign=fakefakefake"}}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            """);

        Assert.Equal(ObsConnectionState.Connected, (await controller.TestConnectionAsync("127.0.0.1", server.Port, null, Ct)).State);
        AssertSent(server, """
            GetVersion {}
            """);
    }

    [Fact]
    public async Task Her_obs_on_another_pc_is_pointed_at_the_lan_address_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(advancedOutput: true);
        var relay = new TestRelay { LanStatus = new LanIngestStatus(true, "rtmp://192.168.1.10:1935", true, LanIngest.FoundMessage) };
        await using var controller = ObsTestFactory.Controller(server.Port, relay: relay, options: new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1), IsLocalHost = _ => false });
        Assert.Equal(ObsConnectionState.Connected, (await controller.ConnectAsync(Ct)).State);
        server.ClearRequests();

        var result = await controller.SetUpAsync(new ObsSetupOptions(AddOverlay: false, EnableSoundMonitoring: false), cancellationToken: Ct);

        Assert.True(result.Success);
        AssertSent(server, """
            GetVersion {}
            GetStreamStatus {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://192.168.1.10:1935","key":"stream-123?expire=1700000000\u0026sign=fakefakefake","use_auth":false}}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetVersion {}
            GetStreamStatus {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            """);
    }

    [Fact]
    public async Task The_built_in_engine_is_connected_set_up_and_streamed_to_with_the_same_requests()
    {
        await using var obs = await FakeObsServer.StartAsync(initialServer: "rtmp://elsewhere.example/live", configure: s => s.AddScene("BRB"));
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        harness.Launcher.DefaultPlan = new FakeEnginePlan { CreatedDefaultCollection = true };
        await using var controller = new ObsController(harness.Settings, new TestSecrets(), harness.Relay, new TestOverlay(), NullLogger<ObsController>.Instance, new ObsWebSocketOptions { RequestTimeout = TimeSpan.FromSeconds(5) }, harness.Supervisor);
        await harness.StartAsync();

        Assert.Equal(ObsConnectionState.Connected, (await controller.ConnectAsync(Ct)).State);
        AssertSent(obs, """
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://127.0.0.1:1935","key":"stream-123?expire=1700000000\u0026sign=fakefakefake","use_auth":false}}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetVideoSettings {}
            GetSceneList {}
            GetInputList {}
            CreateInput {"sceneName":"Scene","inputName":"Stream Studio Overlay","inputKind":"browser_source","inputSettings":{"url":"http://127.0.0.1:17645/overlay?token=fake","width":1920,"height":1080,"reroute_audio":true,"shutdown":false,"restart_when_active":false},"sceneItemEnabled":true}
            GetSceneItemId {"sceneName":"Scene","sourceName":"Stream Studio Overlay"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":1,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"Scene","sceneItemId":1,"sceneItemLocked":true}
            GetSceneItemId {"sceneName":"BRB","sourceName":"Stream Studio Overlay"}
            CreateSceneItem {"sceneName":"BRB","sourceName":"Stream Studio Overlay","sceneItemEnabled":true}
            GetSceneItemList {"sceneName":"BRB"}
            SetSceneItemIndex {"sceneName":"BRB","sceneItemId":1,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"BRB","sceneItemId":1,"sceneItemLocked":true}
            SetInputAudioMonitorType {"inputName":"Stream Studio Overlay","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            """);

        await controller.StartStreamingAsync(Ct);
        await controller.StopStreamingAsync(Ct);
        AssertSent(obs, """
            SetStreamServiceSettings {"streamServiceType":"rtmp_custom","streamServiceSettings":{"server":"rtmp://127.0.0.1:1935","key":"stream-123?expire=1700000000\u0026sign=fakefakefake","use_auth":false}}
            StartStream {}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            StopStream {}
            GetVersion {}
            GetStreamStatus {}
            GetStreamServiceSettings {}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetInputList {}
            GetInputSettings {"inputName":"Stream Studio Overlay"}
            """);
    }

    [Fact]
    public async Task Scenes_are_switched_added_renamed_copied_deleted_and_put_back_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("BRB");
            s.AddInput("Logo", "image_source", new JsonObject { ["file"] = @"C:\pictures\logo.png" }, "Scene");
            s.Scenes[0].Items[0].Locked = true;
            s.AddScene("Props");
            s.AddSceneItem("Scene", "Props");
            s.GroupMembers["Props"] = ["Logo"];
            s.AddInput("Guest mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "guest" }, "BRB");
            var mic = s.Inputs["Guest mic"];
            mic.Filters.Add(new FakeObsServer.FakeFilter("Gate", "noise_gate_filter", new JsonObject { ["open_threshold"] = -26.0 }) { Enabled = false });
            mic.SetVolume(-6);
            mic.Muted = true;
            mic.MonitorType = ObsAudioMath.MonitorAndOutput;
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;

        await studio.GetSceneTransitionsAsync(Ct);
        await studio.SetSceneTransitionAsync(" Fade ", 650, Ct);
        await studio.SetStudioModeAsync(true, Ct);
        await studio.SetStudioModeAsync(false, Ct);
        AssertSent(server, """
            GetSceneTransitionList {}
            GetCurrentSceneTransition {}
            SetCurrentSceneTransition {"transitionName":"Fade"}
            SetCurrentSceneTransitionDuration {"transitionDuration":650}
            SetStudioModeEnabled {"studioModeEnabled":true}
            SetStudioModeEnabled {"studioModeEnabled":false}
            """);

        await studio.AddSceneAsync("Starting", includeOverlay: true, Ct);
        await studio.RenameSceneAsync("Starting", "Starting soon", Ct);
        await studio.DuplicateSceneAsync("Scene", "Scene copy", Ct);
        AssertSent(server, """
            CreateScene {"sceneName":"Starting"}
            CreateInput {"sceneName":"Starting","inputName":"Stream Studio Overlay","inputKind":"browser_source","inputSettings":{"url":"http://127.0.0.1:17645/overlay?token=fake","width":1920,"height":1080,"reroute_audio":true,"shutdown":false,"restart_when_active":false},"sceneItemEnabled":true}
            SetInputAudioMonitorType {"inputName":"Stream Studio Overlay","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            SetSceneItemLocked {"sceneName":"Starting","sceneItemId":1,"sceneItemLocked":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Starting"}
            GetSceneItemList {"sceneName":"Props"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneName {"sceneName":"Starting","newSceneName":"Starting soon"}
            CreateScene {"sceneName":"Scene copy"}
            DuplicateSceneItem {"sceneName":"Scene","sceneItemId":1,"destinationSceneName":"Scene copy"}
            SetSceneItemLocked {"sceneName":"Scene copy","sceneItemId":1,"sceneItemLocked":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Scene copy"}
            GetSceneItemList {"sceneName":"Starting soon"}
            GetSceneItemList {"sceneName":"Props"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            """);

        var recipe = await studio.RemoveSceneAsync("BRB", Ct);
        AssertSent(server, """
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Scene copy"}
            GetSceneItemList {"sceneName":"Starting soon"}
            GetSceneItemList {"sceneName":"Props"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            GetGroupSceneItemList {"sceneName":"Props"}
            GetSceneList {}
            GetInputSettings {"inputName":"Guest mic"}
            GetSourceFilterList {"sourceName":"Guest mic"}
            GetInputVolume {"inputName":"Guest mic"}
            GetInputMute {"inputName":"Guest mic"}
            GetInputAudioMonitorType {"inputName":"Guest mic"}
            GetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":1}
            GetSceneItemExtras {"sceneName":"BRB","sceneItemId":1}
            RemoveScene {"sceneName":"BRB"}
            GetInputSettings {"inputName":"Guest mic"}
            """);

        await studio.RestoreSceneAsync(recipe, Ct);
        await studio.SwitchToSceneAsync("BRB", Ct);
        AssertSent(server, """
            CreateScene {"sceneName":"BRB"}
            CreateInput {"sceneName":"BRB","inputName":"Guest mic","inputKind":"wasapi_input_capture","inputSettings":{"device_id":"guest"},"sceneItemEnabled":false}
            CreateSourceFilter {"sourceName":"Guest mic","filterName":"Gate","filterKind":"noise_gate_filter","filterSettings":{"open_threshold":-26}}
            SetSourceFilterEnabled {"sourceName":"Guest mic","filterName":"Gate","filterEnabled":false}
            SetInputVolume {"inputName":"Guest mic","inputVolumeMul":0.5011872336272722}
            SetInputMute {"inputName":"Guest mic","inputMuted":true}
            SetInputAudioMonitorType {"inputName":"Guest mic","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            SetSceneItemTransform {"sceneName":"BRB","sceneItemId":1,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":1,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"BRB","sceneItemId":1,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":1,"sceneItemEnabled":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene copy"}
            GetSceneItemList {"sceneName":"Starting soon"}
            GetSceneItemList {"sceneName":"Props"}
            GetSceneItemList {"sceneName":"Scene"}
            SetCurrentProgramScene {"sceneName":"BRB"}
            """);
    }

    [Fact]
    public async Task Items_are_shown_locked_moved_renamed_placed_removed_and_put_back_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(overlay: true, configure: s =>
        {
            s.AddScene("BRB");
            s.AddScene("Chat");
            s.AddInput("Background", "image_source", new JsonObject { ["file"] = @"C:\pictures\back.png" }, "Scene");
            s.AddInput("Logo", "image_source", new JsonObject { ["file"] = @"C:\pictures\logo.png" }, "Scene");
            s.AddSceneItem("BRB", "Logo");
            var logo = s.Scenes.Single(x => x.Name == "Scene").Items.Single(i => i.SourceName == "Logo");
            logo.Transform["positionX"] = 100.5;
            logo.Transform["scaleX"] = 0.25;
            logo.Locked = true;
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;
        var background = ItemId(studio, "Scene", "Background");
        var logo = ItemId(studio, "Scene", "Logo");

        await studio.SetItemEnabledAsync("Scene", background, false, Ct);
        await studio.SetItemLockedAsync("Scene", background, true, Ct);
        await studio.SetItemIndexAsync("Scene", background, 2, Ct);
        await studio.MoveItemAsync("Scene", background, -1, Ct);
        await studio.RenameSourceAsync("Logo", "Brand logo", Ct);
        await studio.RenameSourceAsync("Chat", "Just chatting", Ct);
        AssertSent(server, """
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":2,"sceneItemEnabled":false}
            SetSceneItemLocked {"sceneName":"Scene","sceneItemId":2,"sceneItemLocked":true}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":2,"sceneItemIndex":2}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":2,"sceneItemIndex":1}
            SetInputName {"inputName":"Logo","newInputName":"Brand logo"}
            SetSceneName {"sceneName":"Chat","newSceneName":"Just chatting"}
            """);

        var moved = ObsTransform.Identity with { PositionX = 12.5, PositionY = 40, ScaleX = 0.5, ScaleY = 0.5, CropLeft = 3 };
        await studio.SetTransformAsync("Scene", logo, moved, Ct);
        await studio.SetTransformsAsync("Scene", [new ObsItemTransform(logo, moved with { Rotation = 90 }), new ObsItemTransform(background, ObsTransform.Identity with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 960, BoundsHeight = 540 })], Ct);
        await studio.SetItemOrderAsync("Scene", [logo, background], Ct);
        await studio.ApplyLayoutAsync("Scene", logo, ObsLayoutPreset.CameraSmallBottomRight, Ct);
        AssertSent(server, """
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":3,"sceneItemTransform":{"positionX":12.5,"positionY":40,"rotation":0,"scaleX":0.5,"scaleY":0.5,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":3,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":3,"sceneItemTransform":{"positionX":12.5,"positionY":40,"rotation":90,"scaleX":0.5,"scaleY":0.5,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":3,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":2,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":960,"boundsHeight":540}}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":3,"sceneItemIndex":1}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Just chatting"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":3,"sceneItemTransform":{"positionX":1392,"positionY":762,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":10,"cropLeft":3,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":480,"boundsHeight":270}}
            """);

        var recipe = await studio.RemoveItemAsync("Scene", background, Ct);
        await studio.RestoreItemAsync(recipe, Ct);
        AssertSent(server, """
            GetInputSettings {"inputName":"Background"}
            GetSourceFilterList {"sourceName":"Background"}
            GetInputVolume {"inputName":"Background"}
            GetInputMute {"inputName":"Background"}
            GetInputAudioMonitorType {"inputName":"Background"}
            GetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":2}
            GetSceneItemExtras {"sceneName":"Scene","sceneItemId":2}
            RemoveSceneItem {"sceneName":"Scene","sceneItemId":2}
            GetInputSettings {"inputName":"Background"}
            CreateInput {"sceneName":"Scene","inputName":"Background","inputKind":"image_source","inputSettings":{"file":"C:\\pictures\\back.png"},"sceneItemEnabled":false}
            SetInputVolume {"inputName":"Background","inputVolumeMul":1}
            SetInputMute {"inputName":"Background","inputMuted":false}
            SetInputAudioMonitorType {"inputName":"Background","monitorType":"OBS_MONITORING_TYPE_NONE"}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":4,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":960,"boundsHeight":540}}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":4,"sceneItemIndex":2}
            SetSceneItemLocked {"sceneName":"Scene","sceneItemId":4,"sceneItemLocked":true}
            SetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":4,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"Scene","sceneItemId":4,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            """);

        await studio.AddExistingSourceAsync("Just chatting", "Brand logo", Ct);
        await studio.AddExistingSourceAsync("Just chatting", FakeObsServer.OverlayName, Ct);
        await studio.AddOverlayToScenesAsync(cancellationToken: Ct);
        AssertSent(server, """
            CreateSceneItem {"sceneName":"Just chatting","sourceName":"Brand logo","sceneItemEnabled":false}
            GetSceneItemTransform {"sceneName":"BRB","sceneItemId":1}
            SetSceneItemTransform {"sceneName":"Just chatting","sceneItemId":1,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemEnabled {"sceneName":"Just chatting","sceneItemId":1,"sceneItemEnabled":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Just chatting"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            CreateSceneItem {"sceneName":"Just chatting","sourceName":"Stream Studio Overlay","sceneItemEnabled":true}
            SetSceneItemLocked {"sceneName":"Just chatting","sceneItemId":2,"sceneItemLocked":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Just chatting"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            CreateSceneItem {"sceneName":"BRB","sourceName":"Stream Studio Overlay","sceneItemEnabled":true}
            SetSceneItemLocked {"sceneName":"BRB","sceneItemId":2,"sceneItemLocked":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Just chatting"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            """);

        await studio.GetListItemsAsync("Brand logo", "file", Ct);
        await studio.GetInputSettingsAsync("Brand logo", Ct);
        await studio.SetInputSettingsAsync("Brand logo", new JsonObject { ["file"] = @"C:\pictures\new logo.png", ["unload"] = true }, Ct);
        await studio.TryReopenInputAsync("Brand logo", Ct);
        Assert.True(await studio.OpenSourcePropertiesAsync("Brand logo", Ct));
        AssertSent(server, """
            GetInputPropertiesListPropertyItems {"inputName":"Brand logo","propertyName":"file"}
            GetInputSettings {"inputName":"Brand logo"}
            GetInputDefaultSettings {"inputKind":"image_source"}
            SetInputSettings {"inputName":"Brand logo","inputSettings":{"file":"C:\\pictures\\new logo.png","unload":true},"overlay":true}
            SetInputSettings {"inputName":"Brand logo","inputSettings":{"synchronous_activate":true},"overlay":true}
            OpenInputPropertiesDialog {"inputName":"Brand logo"}
            """);
    }

    [Fact]
    public async Task New_sources_are_drafted_cancelled_and_added_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(overlay: true, configure: s => s.AddScene("BRB"));
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;

        await studio.GetInputKindsAsync(Ct);
        var (_, draft) = await studio.GetDeviceChoicesAsync(ObsNewSourceType.Window, "Scene", Ct);
        await studio.CancelDraftAsync(draft!, Ct);
        AssertSent(server, """
            GetInputKindList {"unversioned":false}
            CreateInput {"sceneName":"Scene","inputName":"Window","inputKind":"window_capture","inputSettings":{"window":""},"sceneItemEnabled":false}
            GetInputPropertiesListPropertyItems {"inputName":"Window","propertyName":"window"}
            RemoveInput {"inputName":"Window"}
            """);

        draft = (await studio.GetDeviceChoicesAsync(ObsNewSourceType.Window, "Scene", Ct)).Draft;
        await studio.ListDeviceChoicesAsync(ObsNewSourceType.Window, draft!.InputName, Ct);
        await studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Window, "Game window", DeviceValue: "value-1", Placement: ObsLayoutPreset.Fit), draft, Ct);
        AssertSent(server, """
            CreateInput {"sceneName":"Scene","inputName":"Window","inputKind":"window_capture","inputSettings":{"window":""},"sceneItemEnabled":false}
            GetInputPropertiesListPropertyItems {"inputName":"Window","propertyName":"window"}
            GetInputPropertiesListPropertyItems {"inputName":"Window","propertyName":"window"}
            SetInputSettings {"inputName":"Window","inputSettings":{"window":"value-1"},"overlay":true}
            GetSceneItemTransform {"sceneName":"Scene","sceneItemId":3}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":3,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":1920,"boundsHeight":1080}}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":3,"sceneItemIndex":0}
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":3,"sceneItemEnabled":true}
            SetInputName {"inputName":"Window","newInputName":"Game window"}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            """);

        await studio.AddSourceAsync("Scene", new ObsNewSource(ObsNewSourceType.Picture, "Logo", FilePath: @"C:\pictures\logo.png", Placement: ObsLayoutPreset.TopHalf, AddToAllScenes: true), cancellationToken: Ct);
        await studio.AddSourceAsync("BRB", new ObsNewSource(ObsNewSourceType.Microphone, "Guest mic", DeviceValue: "guest"), cancellationToken: Ct);
        AssertSent(server, """
            CreateInput {"sceneName":"Scene","inputName":"Logo","inputKind":"image_source","inputSettings":{"file":"C:\\pictures\\logo.png"},"sceneItemEnabled":false}
            GetSceneItemTransform {"sceneName":"Scene","sceneItemId":4}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":4,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":1920,"boundsHeight":540}}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemIndex {"sceneName":"Scene","sceneItemId":4,"sceneItemIndex":1}
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":4,"sceneItemEnabled":true}
            GetSceneItemTransform {"sceneName":"Scene","sceneItemId":4}
            CreateSceneItem {"sceneName":"BRB","sourceName":"Logo","sceneItemEnabled":false}
            SetSceneItemTransform {"sceneName":"BRB","sceneItemId":1,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_SCALE_INNER","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0,"boundsWidth":1920,"boundsHeight":540}}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":1,"sceneItemEnabled":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            CreateInput {"sceneName":"BRB","inputName":"Guest mic","inputKind":"wasapi_input_capture","inputSettings":{"device_id":"guest"},"sceneItemEnabled":false}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":2,"sceneItemEnabled":true}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            """);
    }

    [Fact]
    public async Task Cameras_are_checked_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Webcam", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddInput("Webcam 2", "dshow_input", new JsonObject { ["video_device_id"] = "device-1", ["resolution"] = "1280x720" }, "Scene");
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;
        await UntilSentAsync(server, "GetInputPropertiesListPropertyItems", 2);
        server.ClearRequests();

        await studio.CheckCamerasAsync(force: true, Ct);

        AssertSent(server, """
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Scene"}
            GetInputSettings {"inputName":"Webcam"}
            GetInputPropertiesListPropertyItems {"inputName":"Webcam","propertyName":"video_device_id"}
            GetInputSettings {"inputName":"Webcam 2"}
            GetInputPropertiesListPropertyItems {"inputName":"Webcam 2","propertyName":"video_device_id"}
            """);
    }

    [Fact]
    public async Task Effects_are_read_made_changed_and_removed_on_the_engine_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Logo", "image_source", new JsonObject { ["file"] = @"C:\pictures\logo.png" }, "Scene");
            s.Inputs["Logo"].Filters.Add(new FakeObsServer.FakeFilter("Colour", "color_filter_v2", new JsonObject { ["gamma"] = 0.1 }));
            s.FilterDefaults["color_filter_v2"] = new JsonObject { ["gamma"] = 0.0 };
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.GetSourcePropertiesFormAsync("Logo", cancellationToken: Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.GetSourcePropertiesFormAsync("Logo", "Colour", Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.GetSourcePropertiesFormAsync("Logo", "", Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.PressSourcePropertiesButtonAsync("Logo", "refreshnocache", cancellationToken: Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.PressSourcePropertiesButtonAsync("Logo", "reset", "Colour", Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.PressSourcePropertiesButtonAsync("Logo", "reset", "", Ct));
        await Assert.ThrowsAsync<ObsRequestException>(() => studio.GetSourceFilterKindsAsync(Ct));
        await studio.GetSourceFiltersAsync("Logo", Ct);
        await studio.GetSourceFilterDefaultSettingsAsync("color_filter_v2", Ct);
        AssertSent(server, """
            GetSourcePropertiesForm {"sourceName":"Logo"}
            GetSourcePropertiesForm {"sourceName":"Logo","filterName":"Colour"}
            GetSourcePropertiesForm {"sourceName":"Logo"}
            PressInputPropertiesButton {"sourceName":"Logo","propertyName":"refreshnocache"}
            PressSourceFilterPropertiesButton {"sourceName":"Logo","propertyName":"reset","filterName":"Colour"}
            PressSourceFilterPropertiesButton {"sourceName":"Logo","propertyName":"reset"}
            GetSourceFilterKindList {}
            GetSourceFilterList {"sourceName":"Logo"}
            GetSourceFilterDefaultSettings {"filterKind":"color_filter_v2"}
            """);

        await studio.CreateSourceFilterAsync("Logo", "Sharpen", "sharpness_filter_v2", new JsonObject { ["sharpness"] = 0.2 }, Ct);
        await studio.CreateSourceFilterAsync("Logo", "Plain", "scale_filter", cancellationToken: Ct);
        await studio.CreateSourceFilterAsync("Logo", "Crop", "crop_filter", new JsonObject { ["left"] = 10 }, 0, false, Ct);
        await studio.SetSourceFilterSettingsAsync("Logo", "Crop", new JsonObject { ["left"] = 20, ["relative"] = true }, Ct);
        await studio.SetSourceFilterEnabledAsync("Logo", "Crop", true, Ct);
        await studio.SetSourceFilterIndexAsync("Logo", "Crop", 2, Ct);
        await studio.RemoveSourceFilterAsync("Logo", "Sharpen", Ct);
        AssertSent(server, """
            CreateSourceFilter {"sourceName":"Logo","filterName":"Sharpen","filterKind":"sharpness_filter_v2","filterSettings":{"sharpness":0.2}}
            CreateSourceFilter {"sourceName":"Logo","filterName":"Plain","filterKind":"scale_filter","filterSettings":{}}
            CreateSourceFilter {"sourceName":"Logo","filterName":"Crop","filterKind":"crop_filter","filterSettings":{"left":10},"filterIndex":0,"filterEnabled":false}
            SetSourceFilterSettings {"sourceName":"Logo","filterName":"Crop","filterSettings":{"left":20,"relative":true},"overlay":true}
            SetSourceFilterEnabled {"sourceName":"Logo","filterName":"Crop","filterEnabled":true}
            SetSourceFilterIndex {"sourceName":"Logo","filterName":"Crop","filterIndex":2}
            RemoveSourceFilter {"sourceName":"Logo","filterName":"Sharpen"}
            """);
    }

    [Fact]
    public async Task Effects_are_put_back_in_her_obs_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.BecomeHerObs();
            s.AddInput("Camera feed", "image_source", new JsonObject(), "Scene");
            s.Inputs["Camera feed"].Filters.Add(new FakeObsServer.FakeFilter("Colour", "color_filter_v2", new JsonObject()));
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;

        await studio.CreateSourceFilterAsync("Camera feed", "Crop", "crop_filter", new JsonObject { ["left"] = 10 }, 0, false, Ct);
        await studio.CreateSourceFilterAsync("Camera feed", "Background removal", "nvidia_greenscreen_filter", null, 1, true, Ct);
        server.FailRequestType = "SetSourceFilterIndex";
        await Assert.ThrowsAsync<InvalidOperationException>(() => studio.CreateSourceFilterAsync("Camera feed", "Key", "chroma_key_filter_v2", new JsonObject(), 0, true, Ct));

        Assert.Equal(["CreateSourceFilter", "SetSourceFilterEnabled", "SetSourceFilterIndex", "CreateSourceFilter", "SetSourceFilterIndex"], server.OneFrameTypes);
        AssertSent(server, """
            CreateSourceFilter {"sourceName":"Camera feed","filterName":"Crop","filterKind":"crop_filter","filterSettings":{"left":10},"filterIndex":0,"filterEnabled":false}
            SetSourceFilterEnabled {"sourceName":"Camera feed","filterName":"Crop","filterEnabled":false}
            SetSourceFilterIndex {"sourceName":"Camera feed","filterName":"Crop","filterIndex":0}
            CreateSourceFilter {"sourceName":"Camera feed","filterName":"Background removal","filterKind":"nvidia_greenscreen_filter","filterSettings":{},"filterIndex":1,"filterEnabled":true}
            SetSourceFilterIndex {"sourceName":"Camera feed","filterName":"Background removal","filterIndex":1}
            CreateSourceFilter {"sourceName":"Camera feed","filterName":"Key","filterKind":"chroma_key_filter_v2","filterSettings":{},"filterIndex":0,"filterEnabled":true}
            SetSourceFilterIndex {"sourceName":"Camera feed","filterName":"Key","filterIndex":0}
            RemoveSourceFilter {"sourceName":"Camera feed","filterName":"Key"}
            """);
    }

    [Fact]
    public async Task A_game_is_shown_another_way_and_put_back_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddScene("BRB");
            s.AddInput("Background", "image_source", new JsonObject(), "Scene");
            s.AddInput("Game", "game_capture", new JsonObject { ["capture_mode"] = "window", ["window"] = GameWindow, ["priority"] = 1, ["capture_cursor"] = false, ["capture_audio"] = true }, "Scene");
            s.AddSceneItem("BRB", "Game");
            var game = s.Scenes.Single(x => x.Name == "Scene").Items.Single(i => i.SourceName == "Game");
            game.Transform["positionX"] = 160;
            game.Transform["scaleX"] = 0.5;
            game.TikTok = new JsonObject { ["hidden"] = true };
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;

        var window = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Window, Ct);
        await studio.PutGameBackAsync(window, Ct);
        AssertSent(server, """
            GetInputSettings {"inputName":"Game"}
            GetInputDefaultSettings {"inputKind":"game_capture"}
            GetInputKindList {"unversioned":false}
            CreateInput {"sceneName":"BRB","inputName":"Game (window)","inputKind":"window_capture","inputSettings":{"window":"Speedy Racer:UnityWndClass:racer.exe","priority":1,"method":2,"cursor":false,"capture_audio":true},"sceneItemEnabled":false}
            CreateSceneItem {"sceneName":"Scene","sourceName":"Game (window)","sceneItemEnabled":false}
            GetSceneItemTransform {"sceneName":"BRB","sceneItemId":1}
            SetSceneItemTransform {"sceneName":"BRB","sceneItemId":2,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            GetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":1}
            GetSceneItemExtras {"sceneName":"BRB","sceneItemId":1}
            SetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":2,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"BRB","sceneItemId":2,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemTransform {"sceneName":"Scene","sceneItemId":2}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":3,"sceneItemTransform":{"positionX":160,"positionY":0,"rotation":0,"scaleX":0.5,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            GetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":2}
            GetSceneItemExtras {"sceneName":"Scene","sceneItemId":2}
            SetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":3,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"Scene","sceneItemId":3,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC","sceneItemTikTok":{"hidden":true}}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":2,"sceneItemEnabled":true}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":1,"sceneItemEnabled":false}
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":3,"sceneItemEnabled":true}
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":2,"sceneItemEnabled":false}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            SetSceneItemEnabled {"sceneName":"BRB","sceneItemId":1,"sceneItemEnabled":true}
            SetSceneItemEnabled {"sceneName":"Scene","sceneItemId":2,"sceneItemEnabled":true}
            RemoveSceneItem {"sceneName":"BRB","sceneItemId":2}
            RemoveSceneItem {"sceneName":"Scene","sceneItemId":3}
            """);

        var screen = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, Ct);
        await studio.PutGameBackAsync(screen, Ct);
        AssertSent(server, """
            GetInputSettings {"inputName":"Game"}
            GetInputDefaultSettings {"inputKind":"game_capture"}
            CreateInput {"sceneName":"BRB","inputName":"Game (whole screen)","inputKind":"monitor_capture","inputSettings":{"capture_cursor":false},"sceneItemEnabled":false}
            GetInputPropertiesListPropertyItems {"inputName":"Game (whole screen)","propertyName":"monitor_id"}
            SetInputSettings {"inputName":"Game (whole screen)","inputSettings":{"monitor_id":"value-1"},"overlay":true}
            CreateSceneItem {"sceneName":"Scene","sourceName":"Game (whole screen)","sceneItemEnabled":false}
            GetSceneItemTransform {"sceneName":"BRB","sceneItemId":1}
            SetSceneItemTransform {"sceneName":"BRB","sceneItemId":3,"sceneItemTransform":{"positionX":0,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            GetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":1}
            GetSceneItemExtras {"sceneName":"BRB","sceneItemId":1}
            SetSceneItemBlendMode {"sceneName":"BRB","sceneItemId":3,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"BRB","sceneItemId":3,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemTransform {"sceneName":"Scene","sceneItemId":2}
            SetSceneItemTransform {"sceneName":"Scene","sceneItemId":4,"sceneItemTransform":{"positionX":160,"positionY":0,"rotation":0,"scaleX":0.5,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            GetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":2}
            GetSceneItemExtras {"sceneName":"Scene","sceneItemId":2}
            SetSceneItemBlendMode {"sceneName":"Scene","sceneItemId":4,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"Scene","sceneItemId":4,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC","sceneItemTikTok":{"hidden":true}}
            GetSceneItemList {"sceneName":"Scene"}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"BRB"}
            GetSceneItemList {"sceneName":"Scene"}
            RemoveSceneItem {"sceneName":"BRB","sceneItemId":3}
            RemoveSceneItem {"sceneName":"Scene","sceneItemId":4}
            """);
    }

    [Fact]
    public async Task A_camera_added_twice_is_found_shared_and_unshared_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(availableRequests: [.. FakeObsServer.AllRequestTypes, "GetInputAudioSyncOffset"], configure: s =>
        {
            s.AddScene("Chat");
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Chat");
            var copy = s.Scenes.Single(x => x.Name == "Chat").Items.Single(i => i.SourceName == "Capture card 2");
            copy.Transform["positionX"] = 640.0;
            copy.Locked = true;
        });
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;
        await UntilSentAsync(server, "GetInputPropertiesListPropertyItems", 2);
        foreach (var scene in studio.State.Scenes)
        {
            foreach (var camera in scene.Items.Where(item => item.Kind == ObsSourceKind.Camera))
            {
                await studio.SetItemEnabledAsync(scene.Name, camera.Id, true, Ct);
            }
        }

        server.ClearRequests();

        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(Ct));
        AssertSent(server, """
            GetInputSettings {"inputName":"Capture card"}
            GetInputDefaultSettings {"inputKind":"dshow_input"}
            GetInputSettings {"inputName":"Capture card 2"}
            GetInputDefaultSettings {"inputKind":"dshow_input"}
            GetInputSettings {"inputName":"Capture card"}
            GetSourceFilterList {"sourceName":"Capture card"}
            GetInputVolume {"inputName":"Capture card"}
            GetInputMute {"inputName":"Capture card"}
            GetInputAudioMonitorType {"inputName":"Capture card"}
            GetInputSettings {"inputName":"Capture card 2"}
            GetSourceFilterList {"sourceName":"Capture card 2"}
            GetInputVolume {"inputName":"Capture card 2"}
            GetInputMute {"inputName":"Capture card 2"}
            GetInputAudioMonitorType {"inputName":"Capture card 2"}
            GetInputAudioSyncOffset {"inputName":"Capture card"}
            GetInputAudioSyncOffset {"inputName":"Capture card 2"}
            """);

        var share = await studio.ShareDeviceAsync(found, cancellationToken: Ct);
        AssertSent(server, """
            GetSceneItemBlendMode {"sceneName":"Chat","sceneItemId":1}
            GetSceneItemExtras {"sceneName":"Chat","sceneItemId":1}
            CreateSceneItem {"sceneName":"Chat","sourceName":"Capture card","sceneItemEnabled":false}
            SetSceneItemBlendMode {"sceneName":"Chat","sceneItemId":2,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"Chat","sceneItemId":2,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            SetSceneItemTransform {"sceneName":"Chat","sceneItemId":2,"sceneItemTransform":{"positionX":640,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemIndex {"sceneName":"Chat","sceneItemId":2,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"Chat","sceneItemId":2,"sceneItemLocked":true}
            SetSceneItemEnabled {"sceneName":"Chat","sceneItemId":2,"sceneItemEnabled":true}
            GetInputSettings {"inputName":"Capture card 2"}
            GetSourceFilterList {"sourceName":"Capture card 2"}
            GetInputVolume {"inputName":"Capture card 2"}
            GetInputMute {"inputName":"Capture card 2"}
            GetInputAudioMonitorType {"inputName":"Capture card 2"}
            RemoveSceneItem {"sceneName":"Chat","sceneItemId":1}
            GetInputSettings {"inputName":"Capture card 2"}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Chat"}
            GetSceneItemList {"sceneName":"Scene"}
            """);

        await studio.UnshareDeviceAsync(share, Ct);
        AssertSent(server, """
            CreateInput {"sceneName":"Chat","inputName":"Capture card 2","inputKind":"dshow_input","inputSettings":{"video_device_id":"device-1"},"sceneItemEnabled":false}
            SetInputVolume {"inputName":"Capture card 2","inputVolumeMul":1}
            SetInputMute {"inputName":"Capture card 2","inputMuted":false}
            SetInputAudioMonitorType {"inputName":"Capture card 2","monitorType":"OBS_MONITORING_TYPE_NONE"}
            SetSceneItemTransform {"sceneName":"Chat","sceneItemId":3,"sceneItemTransform":{"positionX":640,"positionY":0,"rotation":0,"scaleX":1,"scaleY":1,"alignment":5,"boundsType":"OBS_BOUNDS_NONE","boundsAlignment":0,"cropLeft":0,"cropTop":0,"cropRight":0,"cropBottom":0}}
            SetSceneItemIndex {"sceneName":"Chat","sceneItemId":3,"sceneItemIndex":0}
            SetSceneItemLocked {"sceneName":"Chat","sceneItemId":3,"sceneItemLocked":true}
            SetSceneItemBlendMode {"sceneName":"Chat","sceneItemId":3,"sceneItemBlendMode":"OBS_BLEND_NORMAL"}
            SetSceneItemExtras {"sceneName":"Chat","sceneItemId":3,"sceneItemScaleFilter":"OBS_SCALE_BICUBIC"}
            SetSceneItemEnabled {"sceneName":"Chat","sceneItemId":3,"sceneItemEnabled":true}
            RemoveSceneItem {"sceneName":"Chat","sceneItemId":2}
            GetSceneList {}
            GetStudioModeEnabled {}
            GetVideoSettings {}
            GetInputList {}
            GetSceneItemList {"sceneName":"Chat"}
            GetSceneItemList {"sceneName":"Scene"}
            """);
    }

    [Fact]
    public async Task The_mixer_reads_and_changes_audio_with_the_same_requests()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }, "Scene");
            s.Inputs["Mic"].Filters.Add(new FakeObsServer.FakeFilter("Existing", "noise_suppress_filter_v2", new JsonObject()) { Enabled = false });
            s.AddInput("Desktop Audio", "wasapi_output_capture", new JsonObject(), "Scene");
        });
        var settings = new TestSettings(server.Port);
        settings.Current.Obs.MicInputName = "Mic";
        var (controller, studio) = await OpenStudioAsync(server, settings);
        await using var _ = controller;
        using var __ = studio;
        server.ClearRequests();

        using var audio = new ObsAudioService(controller, studio, settings, new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        await Checks.UntilAsync(() => audio.State.Find("Mic") is not null && audio.State.Find("Desktop Audio") is not null, "the mixer to read both sources");
        AssertSent(server, """
            GetSpecialInputs {}
            GetInputVolume {"inputName":"Mic"}
            GetInputMute {"inputName":"Mic"}
            GetInputAudioMonitorType {"inputName":"Mic"}
            GetSourceFilterList {"sourceName":"Mic"}
            GetInputVolume {"inputName":"Desktop Audio"}
            GetInputMute {"inputName":"Desktop Audio"}
            GetInputAudioMonitorType {"inputName":"Desktop Audio"}
            GetSourceFilterList {"sourceName":"Desktop Audio"}
            """);

        await audio.SetVolumeDbAsync("Mic", -12.5, Ct);
        await audio.SetVolumeDbAsync("Mic", double.NegativeInfinity, Ct);
        await audio.SetMutedAsync("Mic", true, Ct);
        await audio.SetMonitoringAsync("Mic", true, Ct);
        await audio.SetMonitorTypeAsync("Mic", "OBS_MONITORING_TYPE_MONITOR_ONLY", Ct);
        await audio.SetNoiseSuppressionAsync("Mic", true, Ct);
        await audio.SetNoiseGateAsync("Mic", true, Ct);
        await audio.SetNoiseGateAsync("Mic", false, Ct);
        await audio.SetNoiseSuppressionAsync("Desktop Audio", true, Ct);
        await audio.ToggleMicMuteAsync(Ct);
        AssertSent(server, """
            SetInputVolume {"inputName":"Mic","inputVolumeDb":-12.5}
            SetInputVolume {"inputName":"Mic","inputVolumeMul":0}
            SetInputMute {"inputName":"Mic","inputMuted":true}
            SetInputAudioMonitorType {"inputName":"Mic","monitorType":"OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"}
            SetInputAudioMonitorType {"inputName":"Mic","monitorType":"OBS_MONITORING_TYPE_MONITOR_ONLY"}
            GetSourceFilterList {"sourceName":"Mic"}
            SetSourceFilterEnabled {"sourceName":"Mic","filterName":"Existing","filterEnabled":true}
            GetSourceFilterList {"sourceName":"Mic"}
            GetSourceFilterList {"sourceName":"Mic"}
            CreateSourceFilter {"sourceName":"Mic","filterName":"Noise Gate","filterKind":"noise_gate_filter","filterSettings":{}}
            GetSourceFilterList {"sourceName":"Mic"}
            GetSourceFilterList {"sourceName":"Mic"}
            SetSourceFilterEnabled {"sourceName":"Mic","filterName":"Noise Gate","filterEnabled":false}
            GetSourceFilterList {"sourceName":"Mic"}
            GetSourceFilterList {"sourceName":"Desktop Audio"}
            CreateSourceFilter {"sourceName":"Desktop Audio","filterName":"Noise Suppression","filterKind":"noise_suppress_filter_v2","filterSettings":{"method":"rnnoise"}}
            GetSourceFilterList {"sourceName":"Desktop Audio"}
            ToggleInputMute {"inputName":"Mic"}
            """);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    public async Task A_picture_of_a_scene_is_asked_for_with_the_same_request(string format)
    {
        await using var server = await FakeObsServer.StartAsync(supportedImageFormats: [format]);
        var (controller, studio) = await OpenStudioAsync(server);
        await using var _ = controller;
        using var __ = studio;
        using var preview = new ObsPreviewService(controller, studio, new TestVisibility(), TimeProvider.System, NullLogger<ObsPreviewService>.Instance);

        using (var feed = preview.OpenFeed(new ObsPreviewOptions(Width: 123, Fps: 1, Quality: 55)))
        {
            await Checks.UntilAsync(() => feed.Image is not null, "the first picture");
        }

        var first = server.RequestsInOrder.First(r => r.Type == "GetSourceScreenshot");
        Assert.Equal(
            format == "png"
                ? """GetSourceScreenshot {"sourceName":"Scene","imageFormat":"png","imageWidth":123}"""
                : """GetSourceScreenshot {"sourceName":"Scene","imageFormat":"jpg","imageWidth":123,"imageCompressionQuality":55}""",
            Line(first.Type, first.Payload));
    }

    private static async Task<(ObsController Controller, ObsStudioService Studio)> OpenStudioAsync(FakeObsServer server, TestSettings? settings = null)
    {
        var controller = await ObsTestFactory.ConnectedControllerAsync(server, settings);
        var studio = new ObsStudioService(controller, settings ?? new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(Ct);
        server.ClearRequests();
        return (controller, studio);
    }

    private static int ItemId(ObsStudioService studio, string scene, string source) =>
        studio.State.FindScene(scene)!.Items.Single(i => i.SourceName == source).Id;

    private static Task UntilSentAsync(FakeObsServer server, string type, int count) =>
        Checks.UntilAsync(() => server.RequestTypes.Count(t => t == type) >= count, $"{count} × {type}");
}
