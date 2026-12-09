using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.History;

/// <summary>
/// Engine changes follow what they changed, not a name or a number: both engines number a restored scene's items from 1 and
/// a freed name can be taken by something new. These run on a fake that numbers items per scene, as the real ones do.
/// </summary>
[Collection("ObsStudioService static timing")]
public sealed class EngineIdentityTests : IDisposable
{
    private const string Device = "Card:\\\\?\\usb#1";
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    public EngineIdentityTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    private sealed record Rig(FakeObsServer Server, ObsStudioService Studio, UndoHistory History, EngineChanges Changes, EngineMap Map, LayoutHistory Layout) : IAsyncDisposable
    {
        private readonly ObsController _controller = null!;

        public Rig(FakeObsServer server, ObsController controller, ObsStudioService studio, UndoHistory history, EngineChanges changes, EngineMap map, LayoutHistory layout)
            : this(server, studio, history, changes, map, layout) => _controller = controller;

        public string[] Scenes => Server.Scenes.Select(s => s.Name).ToArray();

        public async ValueTask DisposeAsync()
        {
            Layout.Dispose();
            History.Dispose();
            Studio.Dispose();
            await _controller.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    private async Task<Rig> RigAsync(Action<FakeObsServer>? more = null, bool events = false)
    {
        var server = await StartAsync(s =>
        {
            s.AddScene("Spare");
            s.AddInput("Side title", "text_gdiplus_v3", new JsonObject { ["text"] = "Hi" }, "Spare");
            more?.Invoke(s);
        });
        server.EmitStructureEvents = events;
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        foreach (var scene in studio.State.Scenes)
        {
            foreach (var camera in scene.Items.Where(item => item.Kind == ObsSourceKind.Camera))
            {
                await studio.SetItemEnabledAsync(scene.Name, camera.Id, true, TestContext.Current.CancellationToken);
            }
        }

        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => Interlocked.Read(ref _session));
        var map = new EngineMap(() => Interlocked.Read(ref _session));
        var layout = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance, null, history, map);
        return new Rig(server, controller, studio, history, new EngineChanges(studio, history, map), map, layout);
    }

    private static void Done(HistoryResult r) => Assert.True(r.Done, r.ToString());

    private static async Task UntilAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (!condition() && DateTimeOffset.UtcNow < until) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    // Items are numbered 1, 2, 3 in the order they were made, then stacked bottom to top as listed.
    private static void Mix(FakeObsServer s)
    {
        s.AddScene("Mix");
        s.AddInput("Game", "game_capture", new JsonObject(), "Mix");
        s.AddInput("Webcam", "dshow_input", new JsonObject(), "Mix");
        s.AddInput("Logo", "image_source", new JsonObject(), "Mix");
        var items = s.Scenes.Single(x => x.Name == "Mix").Items;
        items.Single(i => i.SourceName == "Webcam").Index = 0;
        items.Single(i => i.SourceName == "Game").Index = 1;
        items.Single(i => i.SourceName == "Logo").Index = 2;
    }

    // Seed 0 is no delay; the others hold every answer back by random milliseconds so a refresh can land at any point.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_restored_scene_numbers_its_items_afresh_and_every_change_still_hits_its_own_item_through_several_cycles(int jitterSeed)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => { Mix(s); if (jitterSeed != 0) s.JitterSeed = jitterSeed; });
        Assert.Equal(["Webcam", "Game", "Logo"], BottomUp(rig.Server, "Mix"));
        Assert.Equal([2, 1, 3], rig.Server.Scenes.Single(s => s.Name == "Mix").Items.OrderBy(i => i.Index).Select(i => i.Id));

        await rig.Changes.SetItemEnabledAsync("Mix", Find(rig.Studio, "Webcam", "Mix").Id, false, ct);
        await rig.Changes.RemoveSceneAsync("Mix", ct);

        for (var cycle = 0; cycle < 3; cycle++)
        {
            Done(await rig.History.UndoAsync(ct));
            Assert.Equal([1, 2, 3], rig.Server.Scenes.Single(s => s.Name == "Mix").Items.OrderBy(i => i.Index).Select(i => i.Id));
            Assert.False(Item(rig.Server, "Webcam", "Mix").Enabled);

            Done(await rig.History.UndoAsync(ct));
            Assert.True(Item(rig.Server, "Webcam", "Mix").Enabled);
            Assert.True(Item(rig.Server, "Game", "Mix").Enabled);
            Assert.True(Item(rig.Server, "Logo", "Mix").Enabled);

            Done(await rig.History.RedoAsync(ct));
            Assert.False(Item(rig.Server, "Webcam", "Mix").Enabled);
            Assert.True(Item(rig.Server, "Game", "Mix").Enabled);
            Done(await rig.History.RedoAsync(ct));
            Assert.DoesNotContain("Mix", rig.Scenes);
        }
    }

    [Fact]
    public async Task A_new_source_that_takes_a_freed_name_is_never_mistaken_for_the_renamed_one()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => s.AddInput("Gadget", "text_gdiplus_v3", new JsonObject { ["text"] = "old" }, "Spare"));

        await rig.Changes.RenameSourceAsync("Gadget", "Widget", ct);
        await rig.Changes.AddSourceAsync("Spare", new ObsNewSource(ObsNewSourceType.WebPage, "Gadget", Url: "https://example.test/a", Width: 100, Height: 100), null, ct);
        Assert.Contains("Widget", rig.Server.Inputs.Keys);
        Assert.Contains("Gadget", rig.Server.Inputs.Keys);

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Widget", rig.Server.Inputs.Keys);
        Assert.DoesNotContain("Gadget", rig.Server.Inputs.Keys);
        Assert.Equal("old", (string?)rig.Server.Inputs["Widget"].Settings["text"]);

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Gadget", rig.Server.Inputs.Keys);
        Assert.DoesNotContain("Widget", rig.Server.Inputs.Keys);

        Done(await rig.History.RedoAsync(ct));
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Widget", rig.Server.Inputs.Keys);
        Assert.Equal("https://example.test/a", (string?)rig.Server.Inputs["Gadget"].Settings["url"]);
    }

    [Fact]
    public async Task A_removed_source_comes_back_as_itself_after_a_rename_was_undone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.Inputs["Camera"].Settings["mark"] = "kept";
            s.Inputs["Camera"].Filters.Add(new FakeObsServer.FakeFilter("Chroma", "chroma_key_filter_v2", new JsonObject()));
        });

        await rig.Changes.RenameSourceAsync("Camera", "Webcam", ct);
        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Camera", rig.Server.Inputs.Keys);

        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        Assert.DoesNotContain("Camera", rig.Server.Inputs.Keys);

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Webcam", rig.Server.Inputs.Keys);
        Assert.Equal("kept", (string?)rig.Server.Inputs["Camera"].Settings["mark"]);
        Assert.Equal("Chroma", Assert.Single(rig.Server.Inputs["Camera"].Filters).Name);

        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Camera", rig.Server.Inputs.Keys);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal("kept", (string?)rig.Server.Inputs["Camera"].Settings["mark"]);
    }

    [Fact]
    public async Task Two_undos_in_a_row_find_what_the_first_put_back_without_a_refresh_between()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        var before = BottomUp(rig.Server);

        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Title").Id, ct);
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        rig.Server.ClearRequests();

        Done(await rig.History.UndoAsync(ct));
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server));
        Done(await rig.History.RedoAsync(ct));
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(["Background"], BottomUp(rig.Server));
    }

    [Fact]
    public async Task A_restored_item_is_shown_only_once_it_is_set_up()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        rig.Server.ClearRequests();

        Done(await rig.History.UndoAsync(ct));

        var requests = rig.Server.RequestsInOrder.Select(r => r.Type).ToList();
        var shown = requests.LastIndexOf("SetSceneItemEnabled");
        Assert.True(shown > requests.IndexOf("SetSceneItemTransform"), string.Join(",", requests));
        Assert.False(rig.Server.Payload("CreateInput").GetProperty("sceneItemEnabled").GetBoolean());
    }

    [Fact]
    public async Task Share_and_unshare_still_work_after_the_scene_they_touched_was_deleted_and_restored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
            s.Scenes.Single(x => x.Name == "Spare").Items.Single(i => i.SourceName == "Capture card 2").Transform["positionX"] = 640.0;
        });
        var found = Assert.Single(await rig.Studio.FindDuplicateDevicesAsync(ct));
        var before = BottomUp(rig.Server, "Spare");

        await rig.Changes.ShareDeviceAsync(found, found.KeepName, "Shared the capture card", ct);
        Assert.DoesNotContain("Capture card 2", rig.Server.Inputs.Keys);
        await rig.Changes.RemoveSceneAsync("Spare", ct);

        Done(await rig.History.UndoAsync(ct));
        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Capture card 2", rig.Server.Inputs.Keys);
        Assert.Equal(before, BottomUp(rig.Server, "Spare"));
        Assert.Equal(640.0, (double?)Item(rig.Server, "Capture card 2", "Spare").Transform["positionX"]);

        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Capture card 2", rig.Server.Inputs.Keys);
        Assert.Contains("Capture card", BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task An_unshare_retry_does_not_grey_because_a_shared_item_it_already_took_out_is_not_found()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
            s.AddInput("Capture card 3", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
        });
        var found = Assert.Single(await rig.Studio.FindDuplicateDevicesAsync(ct));
        var before = BottomUp(rig.Server, "Spare");
        await rig.Changes.ShareDeviceAsync(found, found.KeepName, "Shared the capture card", ct);

        rig.Server.FailRequestTypeOnce = "RemoveSceneItem";
        rig.Server.FailRequestTypeOnceAfter = 1;
        Assert.False((await rig.History.UndoAsync(ct)).Done);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task Share_undo_mute_redo_undo_brings_the_copy_back_muted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
        });
        var found = Assert.Single(await rig.Studio.FindDuplicateDevicesAsync(ct));
        await rig.Changes.ShareDeviceAsync(found, found.KeepName, "Shared the capture card", ct);

        Done(await rig.History.UndoAsync(ct));
        rig.Server.Inputs["Capture card 2"].Muted = true;
        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Capture card 2", rig.Server.Inputs.Keys);
        Done(await rig.History.UndoAsync(ct));
        Assert.True(rig.Server.Inputs["Capture card 2"].Muted);
    }

    [Fact]
    public async Task Share_again_matches_copies_by_scene_and_item_number_because_two_scenes_often_use_the_same_number()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddScene("Third");
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
            s.AddInput("Filler", "text_gdiplus_v3", new JsonObject { ["text"] = "x" }, "Third");
            s.AddInput("Capture card 3", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Third");
        });
        Assert.Equal(Item(rig.Server, "Capture card 2", "Spare").Id, Item(rig.Server, "Capture card 3", "Third").Id);
        var found = Assert.Single(await rig.Studio.FindDuplicateDevicesAsync(ct));
        await rig.Changes.ShareDeviceAsync(found, found.KeepName, "Shared the capture card", ct);

        Done(await rig.History.UndoAsync(ct));
        rig.Server.Inputs["Capture card 3"].Muted = true;
        Done(await rig.History.RedoAsync(ct));
        Done(await rig.History.UndoAsync(ct));

        Assert.False(rig.Server.Inputs["Capture card 2"].Muted);
        Assert.True(rig.Server.Inputs["Capture card 3"].Muted);
    }

    [Fact]
    public async Task An_unshare_that_failed_halfway_puts_back_each_copy_once_when_tried_again()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Scene");
            s.AddInput("Capture card 2", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
            s.AddInput("Capture card 3", "dshow_input", new JsonObject { ["video_device_id"] = Device }, "Spare");
        });
        var found = Assert.Single(await rig.Studio.FindDuplicateDevicesAsync(ct));
        var before = BottomUp(rig.Server, "Spare");
        await rig.Changes.ShareDeviceAsync(found, found.KeepName, "Shared the capture card", ct);

        rig.Server.FailRequestTypeOnce = "CreateInput";
        rig.Server.FailRequestTypeOnceAfter = 1;
        Assert.False((await rig.History.UndoAsync(ct)).Done);
        Assert.True(rig.History.UndoItems.First().Available);
        Done(await rig.History.UndoAsync(ct));

        Assert.Equal(before, BottomUp(rig.Server, "Spare"));
        Assert.Single(BottomUp(rig.Server), n => n == "Capture card");
        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Capture card 2", rig.Server.Inputs.Keys);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server, "Spare"));
    }

    [Fact]
    public async Task Showing_the_game_another_way_can_be_undone_after_a_scene_it_touched_was_deleted_and_restored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Game", "game_capture", new JsonObject { ["capture_mode"] = "window", ["window"] = "Some game:Win:game.exe" }, "Scene");
            s.AddSceneItem("Spare", "Game");
        });
        await rig.Server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked });
        await UntilAsync(() => rig.Studio.State.SourceIssues.Count == 1);
        var sceneBefore = BottomUp(rig.Server);
        var spareBefore = BottomUp(rig.Server, "Spare");

        await rig.Changes.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, "Showed the game another way", ct);
        await rig.Changes.RemoveSceneAsync("Spare", ct);

        Done(await rig.History.UndoAsync(ct));
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(sceneBefore, BottomUp(rig.Server));
        Assert.Equal(spareBefore, BottomUp(rig.Server, "Spare"));
        Assert.True(Item(rig.Server, "Game", "Spare").Enabled);
    }

    [Fact]
    public async Task The_same_game_twice_in_one_scene_gets_each_stand_in_back_in_its_own_spot_through_undo_redo_undo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Game", "game_capture", new JsonObject { ["capture_mode"] = "window", ["window"] = "Some game:Win:game.exe" }, "Scene");
            s.AddSceneItem("Scene", "Game");
        });
        await rig.Server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked });
        await UntilAsync(() => rig.Studio.State.SourceIssues.Count == 1);
        var before = BottomUp(rig.Server);
        Assert.Equal(2, before.Count(n => n == "Game"));

        await rig.Changes.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, "Showed the game another way", ct);
        var shown = BottomUp(rig.Server);
        Assert.Equal(2, shown.Count(n => n.Contains("whole screen", StringComparison.Ordinal)));

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server));
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(shown, BottomUp(rig.Server));
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(before, BottomUp(rig.Server));
        await rig.Studio.RefreshAsync(ct);
        Assert.All(rig.Studio.State.FindScene("Scene")!.Items, i => Assert.True(i.Enabled));
    }

    [Fact]
    public async Task A_scene_restore_that_failed_halfway_is_finished_on_retry_not_made_again_under_another_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveSceneAsync("Spare", ct);

        rig.Server.FailRequestTypeOnce = "CreateInput";
        var first = await rig.History.UndoAsync(ct);
        Assert.False(first.Done);
        Assert.True(Assert.Single(rig.History.UndoItems).Available);
        var again = await rig.History.UndoAsync(ct);
        Done(again);
        Assert.Equal(1, rig.Scenes.Count(n => n.StartsWith("Spare", StringComparison.Ordinal)));
        Assert.Equal(["Side title"], BottomUp(rig.Server, "Spare"));

        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Spare", rig.Scenes);
    }

    [Fact]
    public async Task A_multi_item_restore_that_failed_in_the_middle_is_completed_in_order_on_retry_with_correct_refs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(Mix);
        await rig.Changes.SetItemEnabledAsync("Mix", Find(rig.Studio, "Webcam", "Mix").Id, false, ct);
        await rig.Changes.RemoveSceneAsync("Mix", ct);

        rig.Server.FailRequestTypeOnce = "CreateInput";
        rig.Server.FailRequestTypeOnceAfter = 1;
        var first = await rig.History.UndoAsync(ct);
        Assert.False(first.Done);
        Assert.True(rig.History.UndoItems.First().Available);

        var again = await rig.History.UndoAsync(ct);
        Done(again);
        Assert.Equal(1, rig.Scenes.Count(n => n.StartsWith("Mix", StringComparison.Ordinal)));
        Assert.Equal(["Webcam", "Game", "Logo"], BottomUp(rig.Server, "Mix"));
        Assert.Equal(3, rig.Server.Scenes.Single(s => s.Name == "Mix").Items.Count);

        Done(await rig.History.UndoAsync(ct));
        Assert.True(Item(rig.Server, "Webcam", "Mix").Enabled);
        Assert.True(Item(rig.Server, "Game", "Mix").Enabled);
    }

    [Fact]
    public async Task A_scene_or_item_that_went_through_the_engine_is_gone_and_greys_the_change_without_blocking_older_ones()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(events: true);
        await rig.Changes.SetItemEnabledAsync("Scene", Find(rig.Studio, "Camera").Id, false, ct);
        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);

        rig.Server.Scenes.RemoveAll(s => s.Name == "Fresh");
        await rig.Server.EmitEventAsync("SceneRemoved", new JsonObject { ["sceneName"] = "Fresh", ["isGroup"] = false });
        await UntilAsync(() => rig.Studio.State.FindScene("Fresh") is null);

        var tried = await rig.History.UndoAsync(ct);
        Assert.False(tried.Done);
        Assert.False(rig.History.UndoItems.First().Available);

        Done(await rig.History.UndoAsync(ct));
        Assert.True(Item(rig.Server, "Camera").Enabled);
    }

    [Fact]
    public async Task Undoing_a_copy_that_viewers_are_watching_is_refused_with_a_plain_reason_and_changes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.DuplicateSceneAsync("Spare", "Spare copy", ct);
        await rig.Studio.SwitchToSceneAsync("Spare copy", ct);

        var result = await rig.History.UndoAsync(ct);

        Assert.False(result.Done);
        Assert.Equal(ObsStudioService.SceneOnStream, result.Blocked);
        Assert.Contains("Spare copy", rig.Scenes);
        Assert.True(Assert.Single(rig.History.UndoItems).Available);
    }

    [Fact]
    public async Task A_scene_restored_while_another_took_its_name_comes_back_under_a_new_name_and_redo_deletes_that_one()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveSceneAsync("Spare", ct);
        rig.Server.AddScene("Spare");
        await rig.Studio.RefreshAsync(ct);

        Done(await rig.History.UndoAsync(ct));

        var restored = rig.Scenes.Single(n => n != "Spare" && n.StartsWith("Spare", StringComparison.Ordinal));
        Assert.Equal(["Side title"], BottomUp(rig.Server, restored));
        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain(restored, rig.Scenes);

        Assert.Contains("Spare", rig.Scenes);
        Assert.Empty(rig.Server.Scenes.Single(s => s.Name == "Spare").Items);
    }

    [Fact]
    public async Task Every_kind_of_engine_change_is_greyed_after_the_engine_session_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.SetItemEnabledAsync("Scene", Find(rig.Studio, "Camera").Id, false, ct);
        await rig.Changes.SetItemLockedAsync("Scene", Find(rig.Studio, "Title").Id, true, ct);
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Background").Id, ct);
        await rig.Changes.RenameSourceAsync("Side title", "Side words", ct);
        await rig.Changes.AddSourceAsync("Spare", new ObsNewSource(ObsNewSourceType.WebPage, "Banner", Url: "https://example.test/b", Width: 10, Height: 10), null, ct);
        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);
        await rig.Changes.RenameSceneAsync("Fresh", "Fresher", ct);
        await rig.Changes.DuplicateSceneAsync("Fresher", "Fresher copy", ct);
        await rig.Changes.RemoveSceneAsync("Fresher copy", ct);

        Interlocked.Increment(ref _session);
        rig.History.EngineSessionMayHaveChanged();

        Assert.Equal(9, rig.History.UndoItems.Count);
        Assert.All(rig.History.UndoItems, i => Assert.False(i.Available));
    }

    [Fact]
    public async Task A_scene_inside_another_scene_is_not_deleted_and_a_new_scene_keeps_what_was_put_in_it_for_redo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddScene("Outer");
            s.AddSceneItem("Outer", "Spare");
        });

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => rig.Changes.RemoveSceneAsync("Spare", ct));
        Assert.Contains("Spare", rig.Scenes);

        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);
        rig.Server.AddInput("Late", "text_gdiplus_v3", new JsonObject { ["text"] = "late" }, "Fresh");
        await rig.Studio.RefreshAsync(ct);
        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Fresh", rig.Scenes);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(["Late"], BottomUp(rig.Server, "Fresh"));
    }

    [Fact]
    public async Task A_scene_shown_inside_a_group_is_not_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s =>
        {
            s.AddInput("Crew", "group", new JsonObject(), "Scene");
            s.GroupMembers["Crew"] = ["Spare"];
        });

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => rig.Changes.RemoveSceneAsync("Spare", ct));
        Assert.Contains("Spare", rig.Scenes);
    }

    [Fact]
    public async Task A_restore_that_finds_its_input_name_taken_is_refused_and_works_on_retry_once_the_name_is_free()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveSceneAsync("Spare", ct);
        rig.Server.AddInput("Side title", "text_gdiplus_v3", new JsonObject { ["text"] = "hers" });
        await rig.Studio.RefreshAsync(ct);

        var refused = await rig.History.UndoAsync(ct);
        Assert.False(refused.Done);
        Assert.NotNull(refused.Blocked);
        Assert.True(Assert.Single(rig.History.UndoItems).Available);
        Assert.Equal("hers", (string?)rig.Server.Inputs["Side title"].Settings["text"]);
        Assert.DoesNotContain("Spare", rig.Scenes);

        rig.Server.Inputs.Remove("Side title");
        await rig.Studio.RefreshAsync(ct);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(["Side title"], BottomUp(rig.Server, "Spare"));
        Assert.Equal("Hi", (string?)rig.Server.Inputs["Side title"].Settings["text"]);
    }

    [Fact]
    public async Task A_single_item_put_back_that_failed_halfway_is_finished_on_retry_not_refused_or_doubled()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);

        rig.Server.FailRequestTypeOnce = "SetSceneItemTransform";
        var first = await rig.History.UndoAsync(ct);
        Assert.False(first.Done);
        Assert.True(Assert.Single(rig.History.UndoItems).Available);

        Done(await rig.History.UndoAsync(ct));
        Assert.Single(BottomUp(rig.Server), n => n == "Camera");
        Assert.True(Item(rig.Server, "Camera").Enabled);
    }

    [Fact]
    public async Task Putting_an_item_back_waits_for_a_stale_picture_instead_of_greying()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        rig.Server.ChangeQuietly(() => rig.Server.AddInput("Camera", "dshow_input", new JsonObject(), "Spare"));
        await rig.Studio.RefreshAsync(ct);
        Assert.NotNull(rig.Studio.State.FindInput("Camera"));
        rig.Server.ChangeQuietly(() => rig.Server.Scenes.Single(s => s.Name == "Spare").Items.RemoveAll(i => i.SourceName == "Camera"));
        rig.Server.ChangeQuietly(() => rig.Server.Inputs.Remove("Camera"));

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Camera", BottomUp(rig.Server));
    }

    [Fact]
    public async Task A_shared_source_renamed_after_its_scene_was_deleted_comes_back_under_its_new_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => s.AddSceneItem("Spare", "Camera"));
        await rig.Changes.RemoveSceneAsync("Spare", ct);
        var sceneEntry = rig.History.UndoItems.Single().Id;
        await rig.Changes.RenameSourceAsync("Camera", "Cam B", ct);

        Done(await rig.History.UndoEntryAsync(sceneEntry, ct));

        Assert.Equal(["Side title", "Cam B"], BottomUp(rig.Server, "Spare"));
        Assert.DoesNotContain("Camera", rig.Server.Inputs.Keys);
    }

    [Fact]
    public async Task A_shared_source_that_was_removed_since_is_skipped_as_gone_and_never_swapped_for_whatever_has_its_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => s.AddSceneItem("Spare", "Camera"));
        await rig.Changes.RemoveSceneAsync("Spare", ct);
        var sceneEntry = rig.History.UndoItems.Single().Id;
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        rig.Server.AddInput("Camera", "text_gdiplus_v3", new JsonObject { ["text"] = "someone else" }, "Scene");
        await rig.Studio.RefreshAsync(ct);

        Done(await rig.History.UndoEntryAsync(sceneEntry, ct));

        Assert.Equal(["Side title"], BottomUp(rig.Server, "Spare"));
        Assert.Equal("someone else", (string?)rig.Server.Inputs["Camera"].Settings["text"]);
    }

    [Fact]
    public async Task Putting_back_a_source_that_was_deleted_since_makes_it_again_when_its_name_is_free()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => s.AddSceneItem("Spare", "Camera"));
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        var first = rig.History.UndoItems.Single().Id;
        await rig.Changes.RemoveItemAsync("Spare", Find(rig.Studio, "Camera", "Spare").Id, ct);

        Done(await rig.History.UndoEntryAsync(first, ct));
        Assert.Contains("Camera", BottomUp(rig.Server, "Scene"));
        Assert.Contains("Camera", rig.Server.Inputs.Keys);
    }

    [Fact]
    public async Task Putting_back_a_source_that_was_deleted_since_never_takes_over_a_newer_source_with_its_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync(s => s.AddSceneItem("Spare", "Camera"));
        await rig.Changes.RemoveItemAsync("Scene", Find(rig.Studio, "Camera").Id, ct);
        var first = rig.History.UndoItems.Single().Id;
        await rig.Changes.RemoveItemAsync("Spare", Find(rig.Studio, "Camera", "Spare").Id, ct);
        Assert.DoesNotContain("Camera", rig.Server.Inputs.Keys);
        rig.Server.AddInput("Camera", "dshow_input", new JsonObject { ["text"] = "newer" }, "Spare");
        await rig.Studio.RefreshAsync(ct);

        Assert.False((await rig.History.UndoEntryAsync(first, ct)).Done);
        Assert.DoesNotContain("Camera", BottomUp(rig.Server, "Scene"));
        Assert.Equal("newer", (string?)rig.Server.Inputs["Camera"].Settings["text"]);
    }}
