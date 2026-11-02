using System.Text.Json;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>"Hear it in my headphones" on the built-in engine: which headphones it plays through.</summary>
public sealed class EngineHeadphonesTests
{
    private static readonly FakeEnginePlan TwoDevices = new()
    {
        MonitoringDevices =
        [
            ("{0.0.0.00000000}.{headset}", "Headset Earphone (USB Audio)"),
            ("{0.0.0.00000000}.{speakers}", "Speakers (Realtek(R) Audio)"),
            ("{0.0.0.00000000}.{headset}", "Headset Earphone (USB Audio)"),
        ],
    };

    [Fact]
    public async Task ListsWindowsDefaultFirstAndEachDeviceOnce_AndSwitchesToThePickedOnes()
    {
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = TwoDevices;
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        var headphones = new EngineHeadphones(harness.Supervisor);
        var ct = TestContext.Current.CancellationToken;

        var choice = await headphones.GetAsync(ct);

        Assert.Equal(
            [HeadphonesChoice.DefaultName, "Headset Earphone (USB Audio)", "Speakers (Realtek(R) Audio)"],
            choice.Devices.Select(d => d.Name));
        Assert.Equal(HeadphonesChoice.DefaultId, choice.Devices[0].Value);
        Assert.All(choice.Devices, d => Assert.True(d.Enabled));
        Assert.Equal(HeadphonesChoice.DefaultId, choice.CurrentId);
        Assert.Equal(HeadphonesChoice.DefaultName, choice.CurrentName);

        await headphones.SetAsync("{0.0.0.00000000}.{headset}", "Headset Earphone (USB Audio)", ct);

        Assert.Equal(("{0.0.0.00000000}.{headset}", "Headset Earphone (USB Audio)"), engine.Monitoring);
        choice = await headphones.GetAsync(ct);
        Assert.Equal("{0.0.0.00000000}.{headset}", choice.CurrentId);
        Assert.Equal("Headset Earphone (USB Audio)", choice.CurrentName);

        await headphones.SetAsync("Default", HeadphonesChoice.DefaultName, ct);

        Assert.Equal(("default", "Default"), engine.Monitoring);
    }

    [Fact]
    public async Task SaysPlainlyWhenItCantSwitch()
    {
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = TwoDevices;
        await harness.StartRunningAsync();
        var headphones = new EngineHeadphones(harness.Supervisor);

        var ex = await Assert.ThrowsAsync<ObsException>(() => headphones.SetAsync("{unplugged}", "Old headphones", TestContext.Current.CancellationToken));

        Assert.Equal("Stream Studio couldn't switch listening in to those headphones.", ex.Message);
        Assert.Equal(("default", "Default"), harness.Launcher.Latest!.Monitoring);
    }

    [Fact]
    public async Task SaysWhyWhenTheBuiltInEngineIsOff()
    {
        await using var harness = new EngineTestHarness();
        harness.Settings.Current.VideoEngine = VideoEngineKind.OwnObs;
        await harness.StartAsync();
        var headphones = new EngineHeadphones(harness.Supervisor);

        var ex = await Assert.ThrowsAsync<ObsException>(() => headphones.GetAsync(TestContext.Current.CancellationToken));

        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.IsType<EngineUnavailableException>(ex.InnerException);
        Assert.Empty(harness.Launcher.Started);
    }

    [Fact]
    public void KeepsHeadphonesThatWereUnpluggedAsTheCurrentChoice()
    {
        var choice = EngineHeadphones.Parse(
            Json("""{"devices":[{"name":"Default","id":"default"},{"name":"Speakers","id":"{speakers}"}]}"""),
            Json("""{"deviceName":"Old headphones","deviceId":"{gone}"}"""));

        Assert.Equal(["default", "{speakers}"], choice.Devices.Select(d => d.Value));
        Assert.Equal("{gone}", choice.CurrentId);
        Assert.Equal("Old headphones", choice.CurrentName);
    }

    [Fact]
    public void MatchesTheCurrentDeviceWhateverItsCase_AndNamesNamelessOnesByTheirId()
    {
        var choice = EngineHeadphones.Parse(
            Json("""{"devices":[{"name":"","id":"{ABC}"},{"id":"{def}"},{"name":"No id"},{"name":"Blank","id":"  "}]}"""),
            Json("""{"deviceName":"Headphones","deviceId":"{abc}"}"""));

        Assert.Equal(["default", "{ABC}", "{def}"], choice.Devices.Select(d => d.Value));
        Assert.Equal(["{ABC}", "{def}"], choice.Devices.Skip(1).Select(d => d.Name));
        Assert.Equal("{ABC}", choice.CurrentId);
    }

    [Fact]
    public void FallsBackToWindowsDefaultWhenTheEngineSaysNothingUseful()
    {
        var choice = EngineHeadphones.Parse(Json("""{"devices":"none"}"""), Json("[]"));

        Assert.Equal([HeadphonesChoice.DefaultId], choice.Devices.Select(d => d.Value));
        Assert.Equal(HeadphonesChoice.DefaultId, choice.CurrentId);
        Assert.Equal(HeadphonesChoice.DefaultName, choice.CurrentName);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
