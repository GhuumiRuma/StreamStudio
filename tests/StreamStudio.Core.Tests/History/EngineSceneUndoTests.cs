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
public sealed class EngineSceneUndoTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    public EngineSceneUndoTests()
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
        public string[] Scenes => Server.Scenes.Select(s => s.Name).ToArray();

        public void Dispose()
        {
            Layout.Dispose();
            History.Dispose();
            Studio.Dispose();
        }
    }

    private async Task<(Rig Rig, IAsyncDisposable Cleanup)> RigAsync()
    {
        var server = await StartServerAsync();
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => Interlocked.Read(ref _session));
        var map = new EngineMap(() => Interlocked.Read(ref _session));
        var layout = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance, null, history, map);
        var rig = new Rig(server, studio, history, new EngineChanges(studio, history, map), map, layout);
        return (rig, new Cleanup(server, controller));
    }

    private static Task<FakeObsServer> StartServerAsync() => ObsStudioServiceLayoutTests.StartAsync(s =>
    {
        s.AddScene("Spare");
        s.AddInput("Side camera", "dshow_input", new JsonObject(), "Spare");
        s.AddInput("Side title", "text_gdiplus_v3", new JsonObject { ["text"] = "Hi" }, "Spare");
    });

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
    public async Task A_new_scene_can_be_undone_and_redone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        Assert.Equal("Fresh", await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct));
        Assert.Contains("Fresh", rig.Scenes);

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Fresh", rig.Scenes);
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Fresh", rig.Scenes);
    }

    [Fact]
    public async Task A_rename_can_be_undone_and_redone_and_moves_the_scene_in_its_groups_in_one_entry()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        await rig.Changes.RenameSceneAsync("Spare", "Backup", ct);
        Assert.Contains("Backup", rig.Scenes);
        Assert.Single(rig.History.UndoItems);

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Spare", rig.Scenes);
        Assert.DoesNotContain("Backup", rig.Scenes);
        Done(await rig.History.RedoAsync(ct));
        Assert.Contains("Backup", rig.Scenes);
    }

    [Fact]
    public async Task An_entry_still_finds_its_scene_after_a_later_rename()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);
        var added = rig.History.UndoItems.Single().Id;
        await rig.Changes.RenameSceneAsync("Fresh", "Renamed", ct);

        Done(await rig.History.UndoEntryAsync(added, ct));
        Assert.DoesNotContain("Renamed", rig.Scenes);
        Assert.DoesNotContain("Fresh", rig.Scenes);
    }

    [Fact]
    public async Task A_copy_can_be_undone_and_redone_with_its_items()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        Assert.Equal("Spare copy", await rig.Changes.DuplicateSceneAsync("Spare", "Spare copy", ct));
        Assert.Equal(2, rig.Server.Scenes.Single(s => s.Name == "Spare copy").Items.Count);

        Done(await rig.History.UndoAsync(ct));
        Assert.DoesNotContain("Spare copy", rig.Scenes);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(2, rig.Server.Scenes.Single(s => s.Name == "Spare copy").Items.Count);
    }

    [Fact]
    public async Task A_deleted_scene_comes_back_with_the_same_name_items_and_places_and_can_be_deleted_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        Item(rig.Server, "Side title", "Spare").Transform["positionX"] = 321.0;
        await rig.Studio.RefreshAsync(ct);

        await rig.Changes.RemoveSceneAsync("Spare", ct);
        Assert.DoesNotContain("Spare", rig.Scenes);

        Done(await rig.History.UndoAsync(ct));
        Assert.Contains("Spare", rig.Scenes);
        Assert.Equal(["Side camera", "Side title"], BottomUp(rig.Server, "Spare"));
        Assert.Equal(321.0, (double?)Item(rig.Server, "Side title", "Spare").Transform["positionX"]);

        Done(await rig.History.RedoAsync(ct));
        Assert.DoesNotContain("Spare", rig.Scenes);
    }

    [Fact]
    public async Task A_layout_step_still_works_on_an_item_a_restored_scene_numbered_afresh()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        var title = Find(rig.Studio, "Side title", "Spare");
        var moved = title.Transform with { PositionX = 250 };
        rig.Layout.Record(LayoutStep.Moved("Spare", "Moved “Side title”", [title], [new ObsItemTransform(title.Id, moved)]));
        await rig.Studio.SetTransformAsync("Spare", title.Id, moved, ct);
        await rig.Changes.RemoveSceneAsync("Spare", ct);

        Done(await rig.History.UndoAsync(ct));
        Done(await rig.History.UndoAsync(ct));

        Assert.Equal(0.0, (double?)Item(rig.Server, "Side title", "Spare").Transform["positionX"]);
    }

    [Fact]
    public async Task An_entry_from_before_a_reconnect_is_greyed_with_a_reason()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;
        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);

        Interlocked.Increment(ref _session);
        rig.History.EngineSessionMayHaveChanged();

        var item = Assert.Single(rig.History.UndoItems);
        Assert.False(item.Available);
        Assert.NotNull(item.UnavailableReason);
        Assert.Contains("Fresh", rig.Scenes);
    }

    [Fact]
    public async Task Something_that_is_gone_greys_the_entry_but_a_passing_refusal_keeps_it_available()
    {
        var ct = TestContext.Current.CancellationToken;
        var (rig, cleanup) = await RigAsync();
        await using var _ = cleanup;
        using var __ = rig;

        // Passing: viewers are watching it, so it can't be deleted right now.
        await rig.Changes.AddSceneAsync("Fresh", includeOverlay: false, ct);
        await rig.Studio.SwitchToSceneAsync("Fresh", ct);
        var passing = await rig.History.UndoAsync(ct);
        Assert.False(passing.Done);
        Assert.True(passing.Failed);
        Assert.True(Assert.Single(rig.History.UndoItems).Available);

        // Lasting: someone deleted it in the meantime.
        await rig.Studio.SwitchToSceneAsync("Scene", ct);
        rig.Server.Scenes.RemoveAll(s => s.Name == "Fresh");
        var lasting = await rig.History.UndoAsync(ct);
        Assert.False(lasting.Done);
        Assert.False(lasting.Failed);
        Assert.False(Assert.Single(rig.History.UndoItems).Available);
    }
}
