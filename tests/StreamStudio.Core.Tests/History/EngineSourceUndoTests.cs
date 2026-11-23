using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.History;

[Collection("ObsStudioService static timing")]
public sealed class EngineSourceUndoTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    public EngineSourceUndoTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    private sealed record Rig(FakeObsServer Server, ObsStudioService Studio, UndoHistory History, EngineChanges Changes, EngineMap Map, LayoutHistory Layout) : IDisposable
    {
        public void Dispose()
        {
            Layout.Dispose();
            History.Dispose();
            Studio.Dispose();
        }
    }

    private async Task<(Rig Rig, IAsyncDisposable Cleanup)> RigAsync()
    {
        var server = await ObsStudioServiceLayoutTests.StartAsync(s =>
        {
            s.AddScene("Spare");
            s.AddInput("Side title", "text_gdiplus_v3", new JsonObject { ["text"] = "Hi" }, "Spare");
        });
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => Interlocked.Read(ref _session));
        var map = new EngineMap(() => Interlocked.Read(ref _session));
        var layout = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance, null, history, map);
        var rig = new Rig(server, studio, history, new EngineChanges(studio, history, map), map, layout);
        return (rig, new Cleanup(server, controller));
    }

    private sealed class Cleanup(FakeObsServer server, ObsController controller) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await controller.DisposeAsync();
            await server.DisposeAsync();
        }
    }

    private static void Done(HistoryResult r) => Assert.True(r.Done, r.ToString());

    [Fact]
    public async Task Hiding_and_locking_can_be_undone_and_redone_and_each_is_one_entry()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        var camera = Find(rig.Studio, "Camera").Id;

        await rig.Changes.SetItemEnabledAsync("Scene", camera, false, ct);
        await rig.Changes.SetItemLockedAsync("Scene", camera, true, ct);
        Assert.Equal(2, rig.History.UndoItems.Count);
        Assert.False(Item(rig.Server, "Camera").Enabled);
        Assert.True(Item(rig.Server, "Camera").Locked);

        Done(await rig.History.UndoAsync(ct));
        Assert.False(Item(rig.Server, "Camera").Locked);
        Done(await rig.History.UndoAsync(ct));
        Assert.True(Item(rig.Server, "Camera").Enabled);
        Done(await rig.History.RedoAsync(ct));
        Done(await rig.History.RedoAsync(ct));
        Assert.False(Item(rig.Server, "Camera").Enabled);
        Assert.True(Item(rig.Server, "Camera").Locked);
    }

    [Fact]
    public async Task A_change_to_the_scene_viewers_watch_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        await rig.Changes.SetItemEnabledAsync(rig.Studio.State.ProgramScene!, Find(rig.Studio, "Camera").Id, false, ct);

        Assert.Equal("Hid “Camera” (on stream)", rig.History.UndoItems.Single().Description);
    }

    [Fact]
    public async Task A_removed_item_comes_back_as_it_was_and_a_layout_step_on_it_still_works_and_redo_removes_it_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        var before = BottomUp(rig.Server);
        var oldId = Find(rig.Studio, "Title").Id;

        await rig.Changes.RemoveItemAsync("Scene", oldId, ct);
        Assert.DoesNotContain("Title", BottomUp(rig.Server));

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server));

        // No refresh in between: the restored item is already known, so the next step finds it.
        Assert.Contains(rig.Studio.State.FindScene("Scene")!.Items, i => i.SourceName == "Title");
        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Title", BottomUp(rig.Server));

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server));
        await rig.Changes.SetItemEnabledAsync("Scene", Find(rig.Studio, "Title").Id, false, ct);
        Assert.False(Item(rig.Server, "Title").Enabled);
        Done(await rig.History.UndoAsync(ct));
        Assert.True(Item(rig.Server, "Title").Enabled);
    }

    [Fact]
    public async Task A_scene_viewers_watch_is_never_deleted_even_when_the_local_picture_still_shows_another_scene()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        Assert.Equal("Scene", rig.Studio.State.ProgramScene);
        rig.Server.ProgramScene = "Spare";

        await Assert.ThrowsAnyAsync<Exception>(() => rig.Changes.RemoveSceneAsync("Spare", ct));

        Assert.Contains(rig.Server.Scenes, s => s.Name == "Spare");
        Assert.Equal("Spare", rig.Server.ProgramScene);
    }

    [Fact]
    public async Task A_source_the_engine_holds_for_a_moment_and_deletes_right_after_still_comes_back_with_its_settings()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        rig.Server.RemovedInputLingers = TimeSpan.FromMilliseconds(150);
        var id = Find(rig.Studio, "Title").Id;
        var settings = rig.Server.Inputs["Title"].Settings.ToJsonString();
        await rig.Changes.RemoveItemAsync("Scene", id, ct);
        Assert.Single(rig.History.UndoItems);
        await Task.Delay(300, ct);
        Assert.False(rig.Server.Inputs.ContainsKey("Title"));

        Done(await rig.History.UndoAsync(ct));

        Assert.Equal(settings, rig.Server.Inputs["Title"].Settings.ToJsonString());
        Assert.Contains("Title", BottomUp(rig.Server));
    }

    [Fact]
    public async Task Removing_the_last_item_of_a_source_keeps_its_settings_even_when_the_local_picture_thinks_it_is_used_elsewhere()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        rig.Server.Inputs["Title"].Settings["text"] = "Keep me";
        rig.Server.AddSceneItem("Spare", "Title");
        await rig.Studio.RefreshAsync(ct);
        rig.Server.ChangeQuietly(() => rig.Server.Scenes.Single(s => s.Name == "Spare").Items.RemoveAll(i => i.SourceName == "Title"));

        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Title").Id, ct);
        Assert.DoesNotContain("Title", rig.Server.Inputs.Keys);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("Keep me", (string?)rig.Server.Inputs["Title"].Settings["text"]);
    }

    [Fact]
    public async Task Removing_a_scene_keeps_the_settings_of_an_input_the_local_picture_thinks_is_used_elsewhere()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        rig.Server.Inputs["Side title"].Settings["text"] = "Keep me";
        rig.Server.AddSceneItem("Scene", "Side title");
        await rig.Studio.RefreshAsync(ct);
        rig.Server.ChangeQuietly(() => rig.Server.Scenes.Single(s => s.Name == "Scene").Items.RemoveAll(i => i.SourceName == "Side title"));

        await rig.Changes.RemoveSceneAsync("Spare", ct);
        Assert.DoesNotContain("Side title", rig.Server.Inputs.Keys);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("Keep me", (string?)rig.Server.Inputs["Side title"].Settings["text"]);
    }

    [Fact]
    public async Task Adding_an_existing_source_can_be_undone_and_redone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        var id = await rig.Changes.AddExistingSourceAsync("Spare", "Camera", ct);
        Assert.True(id > 0);
        Assert.Contains("Camera", BottomUp(rig.Server, "Spare"));

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Camera", BottomUp(rig.Server, "Spare"));
        Assert.Contains("Camera", BottomUp(rig.Server));
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Camera", BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task A_new_source_in_every_scene_is_taken_out_of_all_of_them_and_put_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        var source = new ObsNewSource(ObsNewSourceType.WebPage, "Banner", Url: "https://example.test/banner", Width: 400, Height: 100, AddToAllScenes: true);
        await rig.Changes.AddSourceAsync("Scene", source, null, ct);
        Assert.Contains("Banner", BottomUp(rig.Server));
        Assert.Contains("Banner", BottomUp(rig.Server, "Spare"));
        Assert.Single(rig.History.UndoItems);

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Banner", BottomUp(rig.Server));
        Assert.DoesNotContain("Banner", BottomUp(rig.Server, "Spare"));
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Banner", BottomUp(rig.Server));
        Assert.Contains("Banner", BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task The_overlay_added_to_a_scene_can_be_undone_and_redone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        var overlay = rig.Studio.State.OverlaySourceName;

        var result = await rig.Changes.AddOverlayAsync(["Spare"], ct);
        Assert.Equal(1, result.Added);
        Assert.Contains(overlay, BottomUp(rig.Server, "Spare"));

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain(overlay, BottomUp(rig.Server, "Spare"));
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains(overlay, BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task A_source_rename_can_be_undone_and_an_earlier_entry_still_finds_the_source()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        var camera = Find(rig.Studio, "Camera").Id;

        await rig.Changes.SetItemEnabledAsync("Scene", camera, false, ct);
        var hid = rig.History.UndoItems.Single().Id;
        await rig.Changes.RenameSourceAsync("Camera", "Webcam", ct);
        Assert.Contains("Webcam", BottomUp(rig.Server));

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Camera", BottomUp(rig.Server));
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Webcam", BottomUp(rig.Server));

        Done(await rig.History.UndoEntryAsync(hid, ct));
        Assert.True(Item(rig.Server, "Webcam").Enabled);
    }

    [Fact]
    public async Task Removing_a_source_everywhere_style_add_survives_an_engine_restart_as_a_greyed_change()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        await rig.Changes.SetItemEnabledAsync("Scene", Find(rig.Studio, "Camera").Id, false, ct);
        Interlocked.Increment(ref _session);

        var item = rig.History.UndoItems.Single();
        Assert.False(item.Available);
        var result = await rig.History.UndoAsync(ct);
        Assert.False(result.Done);
        Assert.False(Item(rig.Server, "Camera").Enabled);
    }

    [Fact]
    public async Task A_passing_failure_keeps_the_change_available_and_a_gone_item_greys_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        var camera = Find(rig.Studio, "Camera").Id;

        await rig.Changes.SetItemEnabledAsync("Scene", camera, false, ct);

        // The item was removed in the engine itself: the change can never apply.
        await rig.Studio.RemoveItemAsync("Scene", camera, ct);
        var result = await rig.History.UndoAsync(ct);
        Assert.False(result.Done);
        Assert.False(rig.History.UndoItems.Single().Available);
    }
}
