using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.History;

/// <summary>Settings, effects and the mixer: one entry per action, with a real undo and redo.</summary>
[Collection("ObsStudioService static timing")]
public sealed class EngineEditTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldProbe = ObsAudioService.ProbeDebounce;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));

    public EngineEditTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsAudioService.ProbeDebounce = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsAudioService.ProbeDebounce = _oldProbe;
    }

    private sealed class Rig(FakeObsServer server, ObsController controller, ObsStudioService studio, ObsAudioService audio, UndoHistory history, EngineChanges changes) : IAsyncDisposable
    {
        public FakeObsServer Server { get; } = server;
        public ObsStudioService Studio { get; } = studio;
        public ObsAudioService Audio { get; } = audio;
        public UndoHistory History { get; } = history;
        public EngineChanges Changes { get; } = changes;
        public FakeObsServer.FakeInput Cam => Server.Inputs["Cam"];

        public async ValueTask DisposeAsync()
        {
            History.Dispose();
            Audio.Dispose();
            Studio.Dispose();
            await controller.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    private async Task<Rig> RigAsync(bool herObs = false, string keyKind = "chroma_key_filter_v2")
    {
        var server = await StartAsync(s =>
        {
            if (herObs) s.BecomeHerObs();
            s.AddScene("Main");
            s.AddInput("Mic", "wasapi_input_capture", new JsonObject(), "Main").SetVolume(-10);
            var cam = s.AddInput("Cam", "dshow_input", new JsonObject { ["res"] = "1280x720", ["label"] = "a" }, "Main");
            cam.Filters.Add(new FakeObsServer.FakeFilter("Blur", "blur_filter", new JsonObject { ["size"] = 3 }));
            cam.Filters.Add(new FakeObsServer.FakeFilter("Key", keyKind, new JsonObject { ["similarity"] = 400 }));
            cam.Filters.Add(new FakeObsServer.FakeFilter("Crop", "crop_filter", new JsonObject()));
        });
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        var audio = new ObsAudioService(controller, studio, new TestSettings(server.Port), new FakeTimeProvider(), NullLogger<ObsAudioService>.Instance);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => 1);
        var changes = new EngineChanges(studio, history, new EngineMap(() => 1), null, null, audio);
        return new Rig(server, controller, studio, audio, history, changes);
    }

    private static void Done(HistoryResult r) => Assert.True(r.Done, r.ToString());

    private static string[] Names(FakeObsServer.FakeInput input) => input.Filters.Select(f => f.Name).ToArray();

    [Fact]
    public async Task Changing_source_settings_is_one_entry_that_undoes_and_redoes_only_those_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.ChangeInputSettingsAsync("Cam", new JsonObject { ["res"] = "1920x1080" }, new JsonObject { ["res"] = "1280x720" }, cancellationToken: ct);
        Assert.Equal("1920x1080", (string?)rig.Cam.Settings["res"]);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("1280x720", (string?)rig.Cam.Settings["res"]);
        Assert.Equal("a", (string?)rig.Cam.Settings["label"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal("1920x1080", (string?)rig.Cam.Settings["res"]);
    }

    [Fact]
    public async Task Undoing_a_private_link_edit_never_blanks_the_page_and_the_link_is_not_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        rig.Cam.Settings["url"] = "";
        const string link = "https://example.com/widget?token=abc123secret";
        await rig.Changes.ChangeInputSettingsAsync("Cam", new JsonObject { ["url"] = link }, new JsonObject { ["url"] = "" }, cancellationToken: ct);
        Assert.Equal(link, (string?)rig.Cam.Settings["url"]);

        var undone = await rig.History.UndoAsync(ct);
        Assert.False(undone.Done);
        Assert.Equal(link, (string?)rig.Cam.Settings["url"]);
        Assert.DoesNotContain("abc123secret", string.Join("|", rig.History.UndoItems.Concat(rig.History.RedoItems).Select(i => i.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undoing_a_private_link_change_still_puts_back_the_other_fields_such_as_is_local_file()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        rig.Cam.Settings["url"] = "";
        rig.Cam.Settings["is_local_file"] = true;
        const string link = "https://example.com/widget?token=abc123secret";
        await rig.Changes.ChangeInputSettingsAsync("Cam", new JsonObject { ["url"] = link, ["is_local_file"] = false }, new JsonObject { ["url"] = "", ["is_local_file"] = true }, cancellationToken: ct);

        Done(await rig.History.UndoAsync(ct));
        Assert.True((bool?)rig.Cam.Settings["is_local_file"]);
        Assert.Equal(link, (string?)rig.Cam.Settings["url"]);
    }

    [Fact]
    public async Task Typing_in_one_field_becomes_one_entry_that_undoes_to_the_first_value()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        foreach (var text in new[] { "b", "bc", "bcd" })
        {
            await rig.Changes.ChangeFormSettingsAsync("Cam", null, new JsonObject { ["label"] = text }, "label", ct);
        }

        Assert.Single(rig.History.UndoItems);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("a", (string?)rig.Cam.Settings["label"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal("bcd", (string?)rig.Cam.Settings["label"]);
    }

    [Fact]
    public async Task Removing_an_effect_puts_it_back_at_its_place_with_its_settings_and_redo_removes_it_again()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(herObs: true);
        rig.Cam.Filters[1].Enabled = false;

        await rig.Changes.RemoveEffectAsync("Cam", "Key", ct);
        Assert.Equal(["Blur", "Crop"], Names(rig.Cam));

        rig.Server.ClearRequests();
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(["Blur", "Key", "Crop"], Names(rig.Cam));
        Assert.Equal(400, (int?)rig.Cam.Filters[1].Settings["similarity"]);
        Assert.False(rig.Cam.Filters[1].Enabled);
        // The fake, like OBS, ignores place and on/off on creation, so they must have been sent after it, in order.
        var sent = rig.Server.RequestTypes.Where(t => t is "CreateSourceFilter" or "SetSourceFilterEnabled" or "SetSourceFilterIndex").ToArray();
        Assert.Equal(["CreateSourceFilter", "SetSourceFilterEnabled", "SetSourceFilterIndex"], sent);
        // The built-in engine uses these fields on creation (attach off, place, switch on), so they are sent too.
        var created = rig.Server.Payload("CreateSourceFilter");
        Assert.Equal(1, created.GetProperty("filterIndex").GetInt32());
        Assert.False(created.GetProperty("filterEnabled").GetBoolean());

        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(["Blur", "Crop"], Names(rig.Cam));
        Assert.Contains("CreateSourceFilter", rig.Server.OneFrameTypes);
    }

    [Fact]
    public async Task An_effect_that_loads_a_model_is_made_on_its_own_and_only_then_placed_in_one_frame()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(herObs: true, keyKind: "nvidia_greenscreen_filter");
        rig.Cam.Filters[1].Enabled = false;
        await rig.Changes.RemoveEffectAsync("Cam", "Key", ct);

        rig.Server.ClearRequests();
        rig.Server.OneFrameTypes.Clear();
        Done(await rig.History.UndoAsync(ct));

        Assert.Equal(["Blur", "Key", "Crop"], Names(rig.Cam));
        Assert.False(rig.Cam.Filters[1].Enabled);
        Assert.DoesNotContain("CreateSourceFilter", rig.Server.OneFrameTypes);
        Assert.Contains("SetSourceFilterIndex", rig.Server.OneFrameTypes);
    }

    [Fact]
    public async Task The_built_in_engine_gets_the_place_and_on_off_with_one_plain_create()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        rig.Cam.Filters[1].Enabled = false;
        await rig.Changes.RemoveEffectAsync("Cam", "Key", ct);

        rig.Server.ClearRequests();
        rig.Server.OneFrameTypes.Clear();
        Done(await rig.History.UndoAsync(ct));

        Assert.Equal(["Blur", "Key", "Crop"], Names(rig.Cam));
        Assert.False(rig.Cam.Filters[1].Enabled);
        Assert.Empty(rig.Server.OneFrameTypes);
        Assert.DoesNotContain("SetSourceFilterIndex", rig.Server.RequestTypes);
    }

    [Fact]
    public async Task An_effect_put_back_that_stops_halfway_is_taken_off_again_so_a_retry_is_not_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(herObs: true);
        await rig.Changes.RemoveEffectAsync("Cam", "Key", ct);

        rig.Server.FailRequestType = "SetSourceFilterIndex";
        Assert.False((await rig.History.UndoAsync(ct)).Done);
        Assert.Equal(["Blur", "Crop"], Names(rig.Cam));

        rig.Server.FailRequestType = null;
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(["Blur", "Key", "Crop"], Names(rig.Cam));
    }

    [Fact]
    public async Task Adding_turning_off_and_moving_an_effect_each_undo_and_redo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();

        await rig.Changes.AddEffectAsync("Cam", "Sharp", "sharpness_filter_v2", new JsonObject { ["sharpness"] = 0.2 }, ct);
        await rig.Changes.SetEffectEnabledAsync("Cam", "Blur", false, ct);
        await rig.Changes.MoveEffectAsync("Cam", "Crop", 2, 0, ct);
        Assert.Equal(["Crop", "Blur", "Key", "Sharp"], Names(rig.Cam));

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(["Blur", "Key", "Crop", "Sharp"], Names(rig.Cam));
        Done(await rig.History.UndoAsync(ct));
        Assert.True(rig.Cam.Filters[0].Enabled);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(["Blur", "Key", "Crop"], Names(rig.Cam));

        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(["Blur", "Key", "Crop", "Sharp"], Names(rig.Cam));
        Assert.Equal(0.2, (double?)rig.Cam.Filters[3].Settings["sharpness"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.False(rig.Cam.Filters[0].Enabled);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(["Crop", "Blur", "Key", "Sharp"], Names(rig.Cam));
    }

    [Fact]
    public async Task Green_screen_changes_undo_to_the_old_settings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.ChangeEffectSettingsAsync("Cam", "Key", new JsonObject { ["similarity"] = 700 }, new JsonObject { ["similarity"] = 400 }, "green", ct);
        Assert.Equal(700, (int?)rig.Cam.Filters[1].Settings["similarity"]);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(400, (int?)rig.Cam.Filters[1].Settings["similarity"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(700, (int?)rig.Cam.Filters[1].Settings["similarity"]);
    }

    [Fact]
    public async Task Putting_an_effect_back_when_something_else_has_its_name_is_refused_and_can_be_retried()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveEffectAsync("Cam", "Key", ct);
        rig.Cam.Filters.Add(new FakeObsServer.FakeFilter("Key", "color_filter_v2", new JsonObject()));

        var result = await rig.History.UndoAsync(ct);
        Assert.False(result.Done);
        Assert.Single(rig.History.UndoItems);
        rig.Cam.Filters.RemoveAt(rig.Cam.Filters.Count - 1);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("chroma_key_filter_v2", rig.Cam.Filters.Single(f => f.Name == "Key").Kind);
    }

    [Fact]
    public async Task A_volume_drag_is_one_entry_and_monitoring_undoes_on_its_own()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        var mic = rig.Server.Inputs["Mic"];
        await UntilAsync(() => rig.Audio.State.Find("Mic") is { VolumeDb: -10 });

        foreach (var db in new[] { -9.0, -8.0, -6.0 }) await rig.Changes.SetVolumeAsync("Mic", db, ct);
        Assert.Single(rig.History.UndoItems);
        Assert.Equal(-6, mic.VolumeDb, 1);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(-10, mic.VolumeDb, 1);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(-6, mic.VolumeDb, 1);

        await rig.Changes.SetMonitoringAsync("Mic", true, ct);
        Assert.NotEqual("OBS_MONITORING_TYPE_NONE", mic.MonitorType);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("OBS_MONITORING_TYPE_NONE", mic.MonitorType);
    }

    [Fact]
    public async Task Undoing_an_effect_setting_that_was_at_its_default_puts_the_default_back()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        rig.Server.FilterDefaults["crop_filter"] = new JsonObject { ["left"] = 0 };

        await rig.Changes.ChangeFormSettingsAsync("Cam", "Crop", new JsonObject { ["left"] = 50 }, "left", ct);
        Assert.Equal(50, (int?)rig.Cam.Filters[2].Settings["left"]);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(0, (int?)rig.Cam.Filters[2].Settings["left"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(50, (int?)rig.Cam.Filters[2].Settings["left"]);
    }

    [Fact]
    public async Task An_undo_that_would_change_nothing_does_not_report_success()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();

        await rig.Changes.ChangeFormSettingsAsync("Cam", "Crop", new JsonObject { ["left"] = 50 }, "left", ct);
        Assert.False((await rig.History.UndoAsync(ct)).Done);
    }

    [Fact]
    public async Task Undoing_a_monitoring_change_restores_the_exact_type_so_a_headphones_only_sound_never_reaches_the_stream()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        var mic = rig.Server.Inputs["Mic"];
        mic.MonitorType = "OBS_MONITORING_TYPE_MONITOR_ONLY";
        await UntilAsync(() => rig.Audio.State.Find("Mic") is { MonitorType: "OBS_MONITORING_TYPE_MONITOR_ONLY" });

        await rig.Changes.LetViewersHearAsync("Mic", ct);
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT", mic.MonitorType);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_ONLY", mic.MonitorType);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT", mic.MonitorType);
        Done(await rig.History.UndoAsync(ct));

        await rig.Changes.SetMonitoringAsync("Mic", false, ct);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_ONLY", mic.MonitorType);
    }

    [Fact]
    public async Task Undoing_an_edit_follows_a_renamed_source_and_never_touches_a_new_source_that_took_its_old_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.ChangeInputSettingsAsync("Cam", new JsonObject { ["label"] = "z" }, new JsonObject { ["label"] = "a" }, cancellationToken: ct);
        await rig.Changes.RenameSourceAsync("Cam", "Stage cam", ct);
        var other = rig.Server.AddInput("Cam", "dshow_input", new JsonObject { ["label"] = "other" }, "Main");
        await rig.Studio.RefreshAsync(ct);

        Assert.False((await rig.History.UndoAsync(ct)).Done);
        Assert.Equal("other", (string?)other.Settings["label"]);
        Assert.Equal("z", (string?)rig.Server.Inputs["Stage cam"].Settings["label"]);
    }

    [Fact]
    public async Task Saved_layouts_undo_and_redo_save_rename_and_delete()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "ss-layouts-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var library = new LayoutLibrary(paths, NullLogger<LayoutLibrary>.Instance);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => 1);
        var changes = new LayoutLibraryChanges(library, history);
        var layout = new SavedLayout { Name = "Chat spot", SavedAt = _time.GetUtcNow(), Items = [new SavedLayoutItem { SourceName = "Cam", Kind = ObsSourceKind.Camera, Width = 480, Height = 270 }] };
        Assert.NotNull(changes.Save(layout));
        Assert.True(changes.Rename(library.Layouts.Single(), "Chat corner"));
        Assert.True(changes.Delete(library.Layouts.Single()));
        Assert.Empty(library.Layouts);

        Done(await history.UndoAsync(ct));
        Assert.Equal("Chat corner", library.Layouts.Single().Name);
        Done(await history.UndoAsync(ct));
        Assert.Equal("Chat spot", library.Layouts.Single().Name);
        Done(await history.UndoAsync(ct));
        Assert.Empty(library.Layouts);
        Done(await history.RedoAsync(ct));
        Assert.Equal("Chat spot", library.Layouts.Single().Name);
        history.Dispose();
        Directory.Delete(root, true);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (!condition() && DateTimeOffset.UtcNow < until) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }
}
