using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.History;

/// <summary>A change that adds or reorders scene items leaves the picture current, so whatever reads it next sees the change.</summary>
[Collection("ObsStudioService static timing")]
public sealed class EngineStaleStateTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private long _session = 1;

    public EngineStaleStateTests()
    {
        // The scheduled refresh never lands during a test, so only a change that reads OBS itself can leave the picture current.
        ObsStudioService.RefreshDebounce = TimeSpan.FromHours(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    private static readonly ObsNewSource Banner = new(ObsNewSourceType.WebPage, "Banner", Url: "https://example.test/banner", Width: 400, Height: 100);

    private async Task<(FakeObsServer Server, ObsController Controller, ObsStudioService Studio)> StartAsync()
    {
        var server = await ObsStudioServiceLayoutTests.StartAsync(s =>
        {
            s.AddScene("Spare");
            s.AddInput("Side camera", "dshow_input", new JsonObject(), "Spare");
        });
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        return (server, controller, studio);
    }

    private static string[] Names(IObsStudio studio, string scene) => studio.State.FindScene(scene)!.Items.Select(i => i.SourceName).ToArray();

    [Fact]
    public async Task A_new_source_is_in_the_picture_as_soon_as_it_is_added()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, controller, studio) = await StartAsync();
        await using var _ = server;
        await using var __ = controller;
        using var ___ = studio;

        await studio.AddSourceAsync("Spare", Banner, null, ct);

        Assert.Contains("Banner", Names(studio, "Spare"));
    }

    [Fact]
    public async Task A_source_from_another_scene_is_in_the_picture_as_soon_as_it_is_added()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, controller, studio) = await StartAsync();
        await using var _ = server;
        await using var __ = controller;
        using var ___ = studio;

        await studio.AddExistingSourceAsync("Scene", "Side camera", ct);

        Assert.Contains("Side camera", Names(studio, "Scene"));
    }

    [Fact]
    public async Task A_scene_copied_right_after_an_add_has_the_new_source()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, controller, studio) = await StartAsync();
        await using var _ = server;
        await using var __ = controller;
        using var ___ = studio;

        await studio.AddSourceAsync("Spare", Banner, null, ct);
        await studio.DuplicateSceneAsync("Spare", "Spare copy", ct);

        Assert.Contains("Banner", BottomUp(server, "Spare copy"));
    }

    [Fact]
    public async Task A_source_added_and_its_scene_deleted_straight_away_both_come_back_with_undo()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, controller, studio) = await StartAsync();
        await using var _ = server;
        await using var __ = controller;
        using var ___ = studio;
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => Interlocked.Read(ref _session));
        using var ____ = history;
        var map = new EngineMap(() => Interlocked.Read(ref _session));
        using var layout = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance, null, history, map);
        var changes = new EngineChanges(studio, history, map);

        await changes.AddSourceAsync("Spare", Banner, null, ct);
        await changes.RemoveSceneAsync("Spare", ct);
        Assert.DoesNotContain(server.Scenes, s => s.Name == "Spare");

        var undoScene = await history.UndoAsync(ct);
        Assert.True(undoScene.Done, undoScene.ToString());
        var undoAdd = await history.UndoAsync(ct);
        Assert.True(undoAdd.Done, undoAdd.ToString());
        Assert.DoesNotContain("Banner", BottomUp(server, "Spare"));

        var redoAdd = await history.RedoAsync(ct);
        Assert.True(redoAdd.Done, redoAdd.ToString());
        Assert.Contains("Banner", BottomUp(server, "Spare"));
    }
}
