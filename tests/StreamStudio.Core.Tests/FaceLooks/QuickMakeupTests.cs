using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>The makeup switch on Go Live and Record: which cameras it offers, and what switching one on or off does.</summary>
public sealed class QuickMakeupTests
{
    private static readonly string[] s_changes = ["CreateSourceFilter", "SetSourceFilterEnabled", "SetSourceFilterSettings", "RemoveSourceFilter"];

    private static JsonElement Json(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    private static ObsSceneItem Item(int id, string name, ObsSourceKind kind, bool enabled = true) =>
        new(id, name, kind == ObsSourceKind.Scene ? null : "dshow_input", kind, id, enabled, false, false, ObsTransform.Identity);

    private static ObsInputInfo Input(string name, ObsSourceKind kind) => new(name, "dshow_input", "dshow_input", kind);

    private static ObsStudioState OnAir() => ObsStudioState.Disconnected("Overlay") with
    {
        Connected = true,
        ProgramScene = "Live",
        Scenes =
        [
            new ObsScene("Live", 0,
            [
                Item(1, "Webcam", ObsSourceKind.Camera),
                Item(2, "Inner", ObsSourceKind.Scene),
                Item(3, "Hidden camera", ObsSourceKind.Camera, enabled: false),
                Item(4, "Mic", ObsSourceKind.Microphone),
                Item(5, "Setup camera", ObsSourceKind.Camera),
                Item(6, "Muted scene", ObsSourceKind.Scene, enabled: false),
            ]),
            new ObsScene("Inner", 1, [Item(7, "Capture card", ObsSourceKind.Camera), Item(8, "Webcam", ObsSourceKind.Camera)]),
            new ObsScene("Backstage", 2, [Item(9, "Backstage camera", ObsSourceKind.Camera)]),
            new ObsScene("Muted scene", 3, [Item(10, "Muted scene camera", ObsSourceKind.Camera)]),
        ],
        Inputs =
        [
            Input("Webcam", ObsSourceKind.Camera),
            Input("Hidden camera", ObsSourceKind.Camera),
            Input("Mic", ObsSourceKind.Microphone),
            Input("Setup camera", ObsSourceKind.Camera),
            Input("Capture card", ObsSourceKind.Camera),
            Input("Backstage camera", ObsSourceKind.Camera),
            Input("Muted scene camera", ObsSourceKind.Camera),
        ],
        Drafts = new HashSet<string>(["Setup camera"], StringComparer.Ordinal),
    };

    [Fact]
    public void Only_cameras_viewers_can_see_are_offered()
    {
        // The one in a scene shown inside the live scene counts; one that's hidden, in a hidden scene, being added or off air doesn't.
        Assert.Equal(["Webcam", "Capture card"], QuickMakeup.CamerasOnAir(OnAir()));
    }

    [Fact]
    public void Nothing_is_offered_when_nothing_is_on_air()
    {
        Assert.Empty(QuickMakeup.CamerasOnAir(ObsStudioState.Disconnected("Overlay")));
        Assert.Empty(QuickMakeup.CamerasOnAir(OnAir() with { ProgramScene = null }));
        Assert.Empty(QuickMakeup.CamerasOnAir(OnAir() with { ProgramScene = "Gone" }));
    }

    [Fact]
    public async Task Switching_on_adds_the_effect_with_the_light_starter_look()
    {
        await using var server = await ServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);

        await QuickMakeup.SetAsync(studio, "Webcam", true, TestContext.Current.CancellationToken);

        var filter = Assert.Single(server.Inputs["Webcam"].Filters);
        Assert.Equal(FaceLookFilter.Kind, filter.Kind);
        Assert.Equal(FaceLookFilter.DefaultName, filter.Name);
        Assert.True(filter.Enabled);
        var look = FaceLookFilter.LookFrom(Json(filter.Settings));
        Assert.False(look.IsNeutral);
        Assert.Equal(FaceLookFilter.StarterPreset, look.Name);
    }

    [Fact]
    public async Task Switching_on_brings_back_the_effect_the_camera_already_has_with_its_look_as_it_was()
    {
        var glam = FaceLookPresets.Create("Glam")!;
        await using var server = await ServerAsync(camera => camera.Filters.Add(Makeup("Date night", glam, enabled: false)));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        server.ClearRequests();

        await QuickMakeup.SetAsync(studio, "Webcam", true, TestContext.Current.CancellationToken);

        var filter = Assert.Single(server.Inputs["Webcam"].Filters);
        Assert.Equal("Date night", filter.Name);
        Assert.True(filter.Enabled);
        Assert.True(FaceLookFilter.LookFrom(Json(filter.Settings)).SameSettingsAs(glam));
        Assert.DoesNotContain(server.RequestTypes, type => type is "CreateSourceFilter" or "SetSourceFilterSettings" or "RemoveSourceFilter");
    }

    [Fact]
    public async Task Switching_off_switches_it_off_and_keeps_it_and_its_look()
    {
        var glam = FaceLookPresets.Create("Glam")!;
        await using var server = await ServerAsync(camera => camera.Filters.Add(Makeup("Date night", glam, enabled: true)));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        server.ClearRequests();

        await QuickMakeup.SetAsync(studio, "Webcam", false, TestContext.Current.CancellationToken);

        var filter = Assert.Single(server.Inputs["Webcam"].Filters);
        Assert.False(filter.Enabled);
        Assert.True(FaceLookFilter.LookFrom(Json(filter.Settings)).SameSettingsAs(glam));
        Assert.DoesNotContain(server.RequestTypes, type => type is "RemoveSourceFilter" or "SetSourceFilterSettings");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Asking_for_what_it_already_is_changes_nothing(bool on)
    {
        await using var server = await ServerAsync(camera => camera.Filters.Add(Makeup("Makeup", FaceLookPresets.Create("Glam")!, enabled: on)));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        server.ClearRequests();

        await QuickMakeup.SetAsync(studio, "Webcam", on, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(server.RequestTypes, type => s_changes.Contains(type));
    }

    [Fact]
    public async Task Switching_off_a_camera_with_no_effect_adds_nothing()
    {
        await using var server = await ServerAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        server.ClearRequests();

        await QuickMakeup.SetAsync(studio, "Webcam", false, TestContext.Current.CancellationToken);

        Assert.Empty(server.Inputs["Webcam"].Filters);
        Assert.DoesNotContain(server.RequestTypes, type => s_changes.Contains(type));
    }

    [Fact]
    public async Task Other_effects_are_left_alone_and_the_new_one_never_takes_a_name_that_is_used()
    {
        await using var server = await ServerAsync(camera => camera.Filters.Add(new FakeObsServer.FakeFilter(FaceLookFilter.DefaultName, "color_filter_v2", new JsonObject())));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ct = TestContext.Current.CancellationToken;

        await QuickMakeup.SetAsync(studio, "Webcam", true, ct);

        var filters = server.Inputs["Webcam"].Filters;
        Assert.Equal(2, filters.Count);
        Assert.Equal($"{FaceLookFilter.DefaultName} 2", filters.Single(f => FaceLookFilter.IsMakeup(f.Kind)).Name);

        await QuickMakeup.SetAsync(studio, "Webcam", false, ct);

        Assert.True(filters.Single(f => f.Kind == "color_filter_v2").Enabled);
        Assert.False(filters.Single(f => FaceLookFilter.IsMakeup(f.Kind)).Enabled);
    }

    [Fact]
    public async Task Every_copy_is_switched_off_but_only_one_is_switched_on()
    {
        var natural = FaceLookPresets.Create("Natural")!;
        await using var server = await ServerAsync(camera =>
        {
            camera.Filters.Add(Makeup("First", natural, enabled: true));
            camera.Filters.Add(Makeup("Second", natural, enabled: true));
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ct = TestContext.Current.CancellationToken;

        await QuickMakeup.SetAsync(studio, "Webcam", false, ct);
        Assert.All(server.Inputs["Webcam"].Filters, f => Assert.False(f.Enabled));

        await QuickMakeup.SetAsync(studio, "Webcam", true, ct);
        Assert.Equal(["First"], server.Inputs["Webcam"].Filters.Where(f => f.Enabled).Select(f => f.Name));
    }

    [Fact]
    public async Task A_camera_says_whether_it_has_makeup_and_whether_it_is_on()
    {
        var natural = FaceLookPresets.Create("Natural")!;
        await using var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Plain", "dshow_input", null, "Scene");
            s.AddInput("Colour only", "dshow_input", null, "Scene").Filters.Add(new FakeObsServer.FakeFilter("Colour", "color_filter_v2", new JsonObject()));
            s.AddInput("Switched off", "dshow_input", null, "Scene").Filters.Add(Makeup("Makeup", natural, enabled: false));
            s.AddInput("Switched on", "dshow_input", null, "Scene").Filters.Add(Makeup("Makeup", natural, enabled: true));
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(new QuickMakeupState(false, false), await QuickMakeup.ReadAsync(studio, "Plain", ct));
        Assert.Equal(new QuickMakeupState(false, false), await QuickMakeup.ReadAsync(studio, "Colour only", ct));
        Assert.Equal(new QuickMakeupState(true, false), await QuickMakeup.ReadAsync(studio, "Switched off", ct));
        Assert.Equal(new QuickMakeupState(true, true), await QuickMakeup.ReadAsync(studio, "Switched on", ct));
    }

    private static FakeObsServer.FakeFilter Makeup(string name, FaceLook look, bool enabled) =>
        new(name, FaceLookFilter.Kind, FaceLookFilter.Settings(look, FaceLookFilter.DefaultSteadiness, FaceLookFilter.DefaultRate)) { Enabled = enabled };

    private static async Task<FakeObsServer> ServerAsync(Action<FakeObsServer.FakeInput>? configure = null) => await FakeObsServer.StartAsync(configure: s =>
    {
        var camera = s.AddInput("Webcam", "dshow_input", new JsonObject { ["video_device_id"] = "device-1" }, "Scene");
        configure?.Invoke(camera);
    });

    private static async Task<ObsStudioService> StudioAsync(IObsConnection controller)
    {
        var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        return studio;
    }
}
