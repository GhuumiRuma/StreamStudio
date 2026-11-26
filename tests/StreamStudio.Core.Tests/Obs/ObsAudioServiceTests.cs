using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsAudioService static timing")]
public sealed class ObsAudioServiceTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsAudioService.ProbeDebounce;
    public ObsAudioServiceTests() => ObsAudioService.ProbeDebounce = TimeSpan.FromMilliseconds(1);
    public void Dispose() => ObsAudioService.ProbeDebounce = _oldDebounce;

    [Fact]
    public async Task ChannelsComeFromStudioInputsGlobalsAndMainMicSetting()
    {
        await using var server = await AudioServerAsync();
        var settings = new TestSettings(server.Port);
        settings.Current.Obs.MicInputName = "Mic";
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server, settings);
        using var studio = await StudioAsync(controller);
        using var audio = new ObsAudioService(controller, studio, settings, new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);

        await EventuallyAsync(() => audio.State.Channels.Count >= 3);

        Assert.Contains(audio.State.Channels, c => c.Name == "Mic" && c.IsMainMic && c.Kind == ObsSourceKind.Microphone);
        Assert.Contains(audio.State.Channels, c => c.Name == "Desktop Audio" && c.IsGlobal && c.Kind == ObsSourceKind.DesktopAudio);
        Assert.Contains(audio.State.Channels, c => c.Name == "App" && c.Kind == ObsSourceKind.AppAudio);
    }

    [Fact]
    public async Task VolumeMuteMonitoringAndFilterHelpersSendExpectedRequests()
    {
        await using var server = await AudioServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var audio = new ObsAudioService(controller, studio, new TestSettings(server.Port), new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        await EventuallyAsync(() => audio.State.Find("Mic") is not null);
        server.ClearRequests();

        await audio.SetVolumeDbAsync("Mic", double.NegativeInfinity, TestContext.Current.CancellationToken);
        await audio.SetMutedAsync("Mic", true, TestContext.Current.CancellationToken);
        await audio.SetMonitoringAsync("Mic", true, TestContext.Current.CancellationToken);
        await audio.SetNoiseSuppressionAsync("Mic", true, TestContext.Current.CancellationToken);
        await audio.SetNoiseGateAsync("Mic", true, TestContext.Current.CancellationToken);
        await audio.SetNoiseGateAsync("Mic", false, TestContext.Current.CancellationToken);

        Assert.Contains(server.Payloads("SetInputVolume"), p => p.GetProperty("inputVolumeMul").GetDouble() == 0);
        Assert.True(server.Payload("SetInputMute").GetProperty("inputMuted").GetBoolean());
        Assert.Equal(ObsAudioMath.MonitorAndOutput, server.Payload("SetInputAudioMonitorType").GetProperty("monitorType").GetString());
        Assert.Contains(server.Payloads("SetSourceFilterEnabled"), p => p.GetProperty("filterName").GetString() == "Existing" && p.GetProperty("filterEnabled").GetBoolean());
        Assert.Contains(server.Payloads("CreateSourceFilter"), p => p.GetProperty("filterKind").GetString() == ObsAudioMath.NoiseGateKind);
        Assert.Contains(server.Payloads("SetSourceFilterEnabled"), p => p.GetProperty("filterEnabled").GetBoolean() == false);
    }

    [Fact]
    public async Task ToggleMicMuteUsesConfiguredMicAndReturnsNullWithoutMic()
    {
        await using var server = await AudioServerAsync();
        var settings = new TestSettings(server.Port);
        settings.Current.Obs.MicInputName = "Mic";
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server, settings);
        using var studio = await StudioAsync(controller);
        using var audio = new ObsAudioService(controller, studio, settings, new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        await EventuallyAsync(() => audio.State.MainMic is not null);

        var muted = await audio.ToggleMicMuteAsync(TestContext.Current.CancellationToken);
        Assert.True(muted);
        Assert.Equal("Mic", server.Payload("ToggleInputMute").GetProperty("inputName").GetString());

        await using var server2 = await FakeObsServer.StartAsync();
        await using var controller2 = await ObsTestFactory.ConnectedControllerAsync(server2);
        using var studio2 = await StudioAsync(controller2);
        using var audio2 = new ObsAudioService(controller2, studio2, new TestSettings(server2.Port), new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        Assert.Null(await audio2.ToggleMicMuteAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("InputMuteStateChanged")]
    [InlineData("InputVolumeChanged")]
    [InlineData("InputAudioMonitorTypeChanged")]
    [InlineData("SourceFilterCreated")]
    [InlineData("SourceFilterEnableStateChanged")]
    [InlineData("SourceFilterRemoved")]
    public async Task AudioEventsPatchChannels(string eventType)
    {
        await using var server = await AudioServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var audio = new ObsAudioService(controller, studio, new TestSettings(server.Port), new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        await EventuallyAsync(() => audio.State.Find("Mic") is not null);

        var data = eventType switch
        {
            "InputMuteStateChanged" => new JsonObject { ["inputName"] = "Mic", ["inputMuted"] = true },
            "InputVolumeChanged" => new JsonObject { ["inputName"] = "Mic", ["inputVolumeDb"] = -12 },
            "InputAudioMonitorTypeChanged" => new JsonObject { ["inputName"] = "Mic", ["monitorType"] = ObsAudioMath.MonitorAndOutput },
            "SourceFilterCreated" => new JsonObject { ["sourceName"] = "Mic", ["filterName"] = "Noise Gate", ["filterKind"] = ObsAudioMath.NoiseGateKind },
            "SourceFilterEnableStateChanged" => new JsonObject { ["sourceName"] = "Mic", ["filterName"] = "Existing", ["filterEnabled"] = false },
            _ => new JsonObject { ["sourceName"] = "Mic", ["filterName"] = "Existing" },
        };
        await server.EmitEventAsync(eventType, data, ObsEventSubscriptions.Inputs | ObsEventSubscriptions.Filters);

        await EventuallyAsync(() => eventType switch
        {
            "InputMuteStateChanged" => audio.State.Find("Mic")?.Muted == true,
            "InputVolumeChanged" => audio.State.Find("Mic")?.VolumeDb == -12,
            "InputAudioMonitorTypeChanged" => audio.State.Find("Mic")?.Monitoring == true,
            "SourceFilterCreated" => audio.State.Find("Mic")?.NoiseGate == true,
            "SourceFilterEnableStateChanged" => audio.State.Find("Mic")?.NoiseSuppression == false,
            _ => audio.State.Find("Mic")?.NoiseSuppression == false,
        });
    }

    [Fact]
    public async Task WatchLevelsLeaseRequiresWatcherAndVisibilityAndParsesMeters()
    {
        await using var server = await AudioServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var visibility = new TestVisibility(true);
        using var audio = new ObsAudioService(controller, studio, new TestSettings(server.Port), new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance, visibility);

        using var watch = audio.WatchLevels();
        await EventuallyAsync(() => (server.Identifies.Last() & ObsEventSubscriptions.InputVolumeMeters) != 0);
        await server.EmitEventAsync("InputVolumeMeters", new JsonObject { ["inputs"] = new JsonArray(new JsonObject { ["inputName"] = "Mic", ["inputLevelsMul"] = new JsonArray(new JsonArray(0.1, 0.5, 0.25)) }) }, ObsEventSubscriptions.InputVolumeMeters);
        await EventuallyAsync(() => audio.Levels.ContainsKey("Mic"));
        Assert.Equal(ObsAudioMath.MulToDb(0.5), audio.Levels["Mic"].PeakDb, 6);

        visibility.SetVisible(false);
        await EventuallyAsync(() => (server.Identifies.Last() & ObsEventSubscriptions.InputVolumeMeters) == 0);
        Assert.Empty(audio.Levels);
    }

    [Fact]
    public async Task MixerAndMeterListenersThatThrowAreLoggedAndSkipTheListenersAfterThem()
    {
        await using var server = await AudioServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var visibility = new TestVisibility(true);
        var log = new CaptureLogger<ObsAudioService>();
        var later = 0;
        using var audio = new ObsAudioService(controller, studio, new TestSettings(server.Port), new FakeTimeProvider(), log, visibility);
        await EventuallyAsync(() => audio.State.Find("Mic") is not null);
        audio.StateChanged += (sender, _) =>
        {
            Assert.Same(audio, sender);
            throw new InvalidOperationException("The mixer broke.");
        };
        audio.StateChanged += (_, _) => Interlocked.Increment(ref later);
        audio.LevelsChanged += (_, _) => throw new InvalidOperationException("The meter broke.");
        audio.LevelsChanged += (_, _) => Interlocked.Increment(ref later);

        await server.EmitEventAsync("InputMuteStateChanged", new JsonObject { ["inputName"] = "Mic", ["inputMuted"] = true }, ObsEventSubscriptions.Inputs);
        await EventuallyAsync(() => log.Messages.Any(m => m.StartsWith("Debug: A mixer listener failed.", StringComparison.Ordinal) && m.Contains("The mixer broke.", StringComparison.Ordinal)));
        using var watch = audio.WatchLevels();
        await EventuallyAsync(() => (server.Identifies.Last() & ObsEventSubscriptions.InputVolumeMeters) != 0);
        await server.EmitEventAsync("InputVolumeMeters", new JsonObject { ["inputs"] = new JsonArray(new JsonObject { ["inputName"] = "Mic", ["inputLevelsMul"] = new JsonArray(new JsonArray(0.1, 0.5, 0.25)) }) }, ObsEventSubscriptions.InputVolumeMeters);

        await EventuallyAsync(() => log.Messages.Any(m => m.StartsWith("Debug: A level meter listener failed.", StringComparison.Ordinal) && m.Contains("The meter broke.", StringComparison.Ordinal)));
        Assert.Equal(0, Volatile.Read(ref later));
    }

    [Fact]
    public void TheAddSourceWizardsHiddenHelpersNeverJoinTheMixer()
    {
        // A helper mic must never become "the mic" the mute hotkey uses, and a helper camera in the live scene isn't hers yet.
        var helperCamera = new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 1, false, false, false, ObsTransform.Identity);
        var webcam = new ObsSceneItem(2, "Webcam", "dshow_input", ObsSourceKind.Camera, 0, true, false, false, ObsTransform.Identity);
        var studio = ObsStudioState.Disconnected("Overlay") with
        {
            Connected = true,
            ProgramScene = "Scene",
            Scenes = [new ObsScene("Scene", 0, [helperCamera, webcam])],
            Inputs =
            [
                new ObsInputInfo("Mic", "wasapi_input_capture", "wasapi_input_capture", ObsSourceKind.Microphone),
                new ObsInputInfo("Mic 2", "wasapi_input_capture", "wasapi_input_capture", ObsSourceKind.Microphone),
                new ObsInputInfo("Camera", "dshow_input", "dshow_input", ObsSourceKind.Camera),
                new ObsInputInfo("Webcam", "dshow_input", "dshow_input", ObsSourceKind.Camera),
            ],
            Drafts = new HashSet<string>(["Mic 2", "Camera"], StringComparer.Ordinal),
        };

        var candidates = ObsAudioService.Candidates(studio, new HashSet<string>(StringComparer.Ordinal));
        var withoutHelpers = ObsAudioService.Candidates(studio with { Drafts = new HashSet<string>(StringComparer.Ordinal) }, new HashSet<string>(StringComparer.Ordinal));

        Assert.Equal(new[] { "Mic", "Webcam" }, candidates.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Camera", "Mic", "Mic 2", "Webcam" }, withoutHelpers.Order(StringComparer.Ordinal).ToArray());
    }

    private static async Task<FakeObsServer> AudioServerAsync() => await FakeObsServer.StartAsync(configure: s =>
    {
        var mic = s.AddInput("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }, "Scene");
        mic.Filters.Add(new FakeObsServer.FakeFilter("Existing", ObsAudioMath.NoiseSuppressionKind, new JsonObject()) { Enabled = false });
        s.AddInput("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" });
        s.AddInput("App", "wasapi_process_output_capture", new JsonObject { ["window"] = "game" }, "Scene");
    });

    private static async Task<ObsStudioService> StudioAsync(IObsConnection controller)
    {
        var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        return studio;
    }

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

[CollectionDefinition("ObsAudioService static timing", DisableParallelization = true)]
public sealed class ObsAudioServiceCollection;
