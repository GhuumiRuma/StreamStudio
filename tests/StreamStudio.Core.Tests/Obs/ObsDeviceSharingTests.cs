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

    [Fact]
    public async Task SharingKeepsEachItemsPlaceAndFiltersThenUndoPutsTheCopyBack()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.Inputs["Capture card 2"].Filters.Add(new FakeObsServer.FakeFilter("Sharpen", "sharpness_filter_v2", new JsonObject { ["sharpness"] = 0.3 }));
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await studio.FindDuplicateDevicesAsync(token));
        var before = studio.State.Scenes.Single(s => s.Name == "Chat").Items.Select(i => i.SourceName).ToArray();

        var share = await studio.ShareDeviceAsync(found, token);

        var chat = studio.State.Scenes.Single(s => s.Name == "Chat");
        Assert.DoesNotContain(studio.State.Inputs, i => i.Name == "Capture card 2");
        var shared = Assert.Single(chat.Items, i => i.SourceName == "Capture card");
        Assert.Equal(before.Select(n => n == "Capture card 2" ? "Capture card" : n), chat.Items.Select(i => i.SourceName));
        Assert.Equal(640, shared.Transform.PositionX);
        Assert.Equal(0.5, shared.Transform.ScaleX);
        Assert.True(shared.Locked);
        Assert.True(shared.Enabled);
        Assert.Contains((await studio.GetSourceFiltersAsync("Capture card", token)), f => f.Name == "Sharpen");

        await studio.UnshareDeviceAsync(share, token);

        chat = studio.State.Scenes.Single(s => s.Name == "Chat");
        Assert.Contains(studio.State.Inputs, i => i.Name == "Capture card 2");
        Assert.Equal(before, chat.Items.Select(i => i.SourceName));
        Assert.Single(studio.State.Scenes.Single(s => s.Name == "Scene").Items);
        Assert.Empty(await studio.GetSourceFiltersAsync("Capture card", token));
        Assert.Contains((await studio.GetSourceFiltersAsync("Capture card 2", token)), f => f.Name == "Sharpen");
    }

    [Fact]
    public async Task ASceneThatAlreadyShowsTheKeptSourceJustDropsTheCopy()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            TwoCopies(s);
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Chat");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;

        await studio.ShareDeviceAsync(Assert.Single(await studio.FindDuplicateDevicesAsync(token)), token);

        Assert.Single(studio.State.Scenes.Single(s => s.Name == "Chat").Items, i => i.SourceName == "Capture card");
    }
}
