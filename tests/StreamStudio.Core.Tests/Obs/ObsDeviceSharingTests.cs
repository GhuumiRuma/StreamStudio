using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsStudioService static timing")]
public sealed class ObsDeviceSharingTests : IDisposable
{
    private const string Device = "Capture Card:\\\\?\\usb#1";
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    public ObsDeviceSharingTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    private static ObsStudioService CreateStudio(IObsConnection connection) =>
        new(connection, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);

    private static void TwoCopies(FakeObsServer s)
    {
        s.AddScene("Chat");
        s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
        s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Chat");
        s.AddInput("Webcam", "dshow_input", new JsonObject { ["video_device_id"] = "Other:\\\\?\\usb#2" }, "Chat");
        var copy = s.Scenes.Single(x => x.Name == "Chat").Items.Single(i => i.SourceName == "Capture card 2");
        copy.Transform["positionX"] = 640.0;
        copy.Transform["scaleX"] = 0.5;
        copy.Locked = true;
    }

    [Fact]
    public async Task FindsTheSameDeviceAddedTwiceButNotDifferentDevices()
    {
        await using var server = await FakeObsServer.StartAsync(configure: TwoCopies);
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("Capture card", found.KeepName);
        Assert.Equal(["Capture card 2"], found.DuplicateNames);
        Assert.True(found.LooksLikeCaptureCard);
        Assert.DoesNotContain(found.DuplicateNames.Append(found.KeepName), n => n == "Webcam");
    }

    private static async Task<(ObsStudioService Studio, ObsController Controller)> OpenAsync(FakeObsServer server)
    {
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = CreateStudio(controller);
        var token = TestContext.Current.CancellationToken;
        await studio.RefreshAsync(token);
        foreach (var scene in studio.State.Scenes)
        {
            foreach (var camera in scene.Items.Where(item => item.Kind == ObsSourceKind.Camera))
            {
                await studio.SetItemEnabledAsync(scene.Name, camera.Id, true, token);
            }
        }

        return (studio, controller);
    }

    private static FakeObsServer.FakeSceneItem ChatItem(FakeObsServer server, string source) =>
        server.Scenes.Single(x => x.Name == "Chat").Items.Single(i => i.SourceName == source);

    [Fact]
    public async Task SharingKeepsEachItemsPlaceThenUndoPutsTheCopyBack()
    {
        await using var server = await FakeObsServer.StartAsync(configure: TwoCopies);
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        Assert.True(found.SetupsMatch);
        Assert.Null(found.BlockedReason);
        var before = studio.State.Scenes.Single(s => s.Name == "Chat").Items.Select(i => i.SourceName).ToArray();

        var share = await studio.ShareDeviceAsync(found, cancellationToken: token);

        var chat = studio.State.Scenes.Single(s => s.Name == "Chat");
        Assert.DoesNotContain(studio.State.Inputs, i => i.Name == "Capture card 2");
        var shared = Assert.Single(chat.Items, i => i.SourceName == "Capture card");
        Assert.Equal(before.Select(n => n == "Capture card 2" ? "Capture card" : n), chat.Items.Select(i => i.SourceName));
        Assert.Equal(640, shared.Transform.PositionX);
        Assert.Equal(0.5, shared.Transform.ScaleX);
        Assert.True(shared.Locked);
        Assert.True(shared.Enabled);

        await studio.UnshareDeviceAsync(share, token);

        chat = studio.State.Scenes.Single(s => s.Name == "Chat");
        Assert.Contains(studio.State.Inputs, i => i.Name == "Capture card 2");
        Assert.Equal(before, chat.Items.Select(i => i.SourceName));
        Assert.Single(studio.State.Scenes.Single(s => s.Name == "Scene").Items);
    }

    [Fact]
    public async Task CopiesWithDifferentEffectsAreNeverMixedAndTheChosenSetupWins()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.Inputs["Capture card 2"].Filters.Add(new FakeObsServer.FakeFilter("Sharpen", "sharpness_filter_v2", new JsonObject { ["sharpness"] = 0.3 }));
        });
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        Assert.False(found.SetupsMatch);

        var share = await studio.ShareDeviceAsync(found, "Capture card", token);

        Assert.Empty(await studio.GetSourceFiltersAsync("Capture card", token));
        await studio.UnshareDeviceAsync(share, token);
        Assert.Contains(await studio.GetSourceFiltersAsync("Capture card 2", token), f => f.Name == "Sharpen");

        found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        await studio.ShareDeviceAsync(found, "Capture card 2", token);

        Assert.DoesNotContain(studio.State.Inputs, i => i.Name == "Capture card");
        Assert.All(studio.State.Scenes.Where(s => s.Name is "Scene" or "Chat"), s => Assert.Contains(s.Items, i => i.SourceName == "Capture card 2"));
        Assert.Contains(await studio.GetSourceFiltersAsync("Capture card 2", token), f => f.Name == "Sharpen");
    }

    [Fact]
    public async Task DifferentDeviceSettingsCountAsDifferentSetups()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.Inputs["Capture card 2"].Settings["fps"] = 30;
        });
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;

        Assert.False(Assert.Single(await studio.FindDuplicateDevicesAsync(TestContext.Current.CancellationToken)).SetupsMatch);
    }

    [Fact]
    public async Task ASceneThatShowsBothCopiesKeepsBothPictures()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.AddSceneItem("Chat", "Capture card");
        });
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;

        var share = await studio.ShareDeviceAsync(Assert.Single(await studio.FindDuplicateDevicesAsync(token)), cancellationToken: token);

        Assert.Equal(2, studio.State.Scenes.Single(s => s.Name == "Chat").Items.Count(i => i.SourceName == "Capture card"));

        await studio.UnshareDeviceAsync(share, token);

        var chat = studio.State.Scenes.Single(s => s.Name == "Chat");
        Assert.Single(chat.Items, i => i.SourceName == "Capture card");
        Assert.Single(chat.Items, i => i.SourceName == "Capture card 2");
    }

    [Fact]
    public async Task EachItemsBlendScaleAndTikTokPlacementSurviveSharingAndUndo()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            var copy = ChatItem(s, "Capture card 2");
            copy.BlendMode = "OBS_BLEND_ADDITIVE";
            copy.ScaleFilter = "OBS_SCALE_LANCZOS";
            copy.TikTok = new JsonObject { ["x"] = 12, ["hidden"] = true };
        });
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;

        var share = await studio.ShareDeviceAsync(Assert.Single(await studio.FindDuplicateDevicesAsync(token)), cancellationToken: token);

        var shared = ChatItem(server, "Capture card");
        Assert.Equal("OBS_BLEND_ADDITIVE", shared.BlendMode);
        Assert.Equal("OBS_SCALE_LANCZOS", shared.ScaleFilter);
        Assert.Equal(12, shared.TikTok?["x"]?.GetValue<int>());
        Assert.True(shared.TikTok?["hidden"]?.GetValue<bool>());

        await studio.UnshareDeviceAsync(share, token);

        var back = ChatItem(server, "Capture card 2");
        Assert.Equal("OBS_BLEND_ADDITIVE", back.BlendMode);
        Assert.Equal("OBS_SCALE_LANCZOS", back.ScaleFilter);
        Assert.Equal(12, back.TikTok?["x"]?.GetValue<int>());
    }

    [Fact]
    public async Task ACopyInsideAGroupIsNeverSharedOrDeleted()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.AddInput("Face group", "group", new JsonObject(), "Scene");
            s.GroupMembers["Face group"] = ["Capture card 2"];
        });
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;

        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));

        Assert.NotNull(found.BlockedReason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ShareDeviceAsync(found, cancellationToken: token));
        Assert.Contains(studio.State.Inputs, i => i.Name == "Capture card 2");
    }

    [Fact]
    public async Task AFailureHalfwayPutsEverythingBackAndSaysNothingWasLeftHalfDone()
    {
        await using var server = await FakeObsServer.StartAsync(configure: TwoCopies);
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        server.FailRequestType = "SetSceneItemEnabled";

        var ex = await Assert.ThrowsAsync<ObsRequestException>(() => studio.ShareDeviceAsync(found, cancellationToken: token));

        server.FailRequestType = null;
        Assert.False(ex.Data.Contains(ObsDeviceShare.LeftHalfDoneKey));
        Assert.Equal(["Capture card 2", "Webcam"], server.Scenes.Single(s => s.Name == "Chat").Items.Select(i => i.SourceName).Order().ToArray());
        Assert.Contains(studio.State.Inputs, i => i.Name == "Capture card 2");
    }

    [Fact]
    public async Task AnItemThatCouldNotBeRemovedIsNotPutBackAgainByTheRollback()
    {
        await using var server = await FakeObsServer.StartAsync(configure: TwoCopies);
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        var before = server.Scenes.ToDictionary(s => s.Name, s => s.Items.Select(i => i.SourceName).Order().ToArray());
        server.FailRequestTypeOnce = "RemoveSceneItem";

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.ShareDeviceAsync(found, cancellationToken: token));

        foreach (var scene in server.Scenes) Assert.Equal(before[scene.Name], scene.Items.Select(i => i.SourceName).Order().ToArray());
    }

    [Fact]
    public async Task WhenPuttingThingsBackFailsTooTheOriginalFailureIsKeptAndMarked()
    {
        await using var server = await FakeObsServer.StartAsync(configure: TwoCopies);
        var (studio, controller) = await OpenAsync(server);
        using var _ = studio;
        await using var __ = controller;
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        server.FailRequestType = "RemoveSceneItem";

        var ex = await Assert.ThrowsAsync<ObsRequestException>(() => studio.ShareDeviceAsync(found, cancellationToken: token));

        Assert.True(ex.Data.Contains(ObsDeviceShare.LeftHalfDoneKey));
    }
}