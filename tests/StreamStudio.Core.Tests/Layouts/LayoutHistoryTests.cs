using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tests.Presentation;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.Layouts;

[Collection("ObsStudioService static timing")]
public sealed class LayoutHistoryTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));

    public LayoutHistoryTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    [Fact]
    public void A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        var studio = StubInterface.Create<IObsStudio>();
        StubInterface.Of(studio).Set("State", ObsStudioState.Disconnected("Stream Studio overlay"));
        var log = new CaptureLogger<LayoutHistory>();
        using var global = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, null);
        using var history = new LayoutHistory(studio, _time, log, null, global);
        var later = 0;
        history.Changed += (sender, _) =>
        {
            Assert.Same(history, sender);
            throw new InvalidOperationException("The page broke.");
        };
        history.Changed += (_, _) => later++;

        global.InvalidateEngineEntries();

        Assert.Equal(0, later);
        Assert.Contains(log.Messages, m => m.StartsWith("Warning: A layout history listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChangeCanBeUndoneAndRedone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        var changes = 0;
        history.Changed += (_, _) => Interlocked.Increment(ref changes);

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Line up")
        {
            Transforms = [new(camera.Id, camera.Transform with { PositionX = 100 }), new(title.Id, title.Transform with { PositionX = 200 })],
        }, ct));

        Assert.Equal(100, X(server, "Camera"));
        Assert.Equal(200, X(server, "Title"));
        Assert.Equal("Line up", history.PeekUndo("Scene")?.Description);
        Assert.Equal(_time.GetUtcNow(), history.PeekUndo("Scene")?.At);
        Assert.Null(history.PeekRedo("Scene"));
        Assert.Null(history.PeekUndo("Another scene"));
        Assert.Null(history.PeekUndo(null));

        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Camera"));
        Assert.Equal(0, X(server, "Title"));
        Assert.Null(history.PeekUndo("Scene"));
        Assert.Equal("Line up", history.PeekRedo("Scene")?.Description);
        Assert.False(await history.UndoAsync("Scene", ct));

        Assert.True(await history.RedoAsync("Scene", ct));
        Assert.Equal(100, X(server, "Camera"));
        Assert.Equal(200, X(server, "Title"));
        Assert.False(await history.RedoAsync("Scene", ct));
        Assert.True(changes >= 3);
    }

    [Fact]
    public async Task ChangeThatMovesNothingIsNotKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var camera = Find(studio, "Camera");
        var ids = BottomUpIds(studio);
        server.ClearRequests();

        Assert.False(await history.ChangeAsync(new LayoutChange("Scene", "Nothing")
        {
            Transforms = [new(camera.Id, camera.Transform with { PositionX = 0.001 }), new(9999, camera.Transform with { PositionX = 5 })],
            BottomFirst = ids,
        }, ct));

        Assert.Null(history.PeekUndo("Scene"));
        Assert.Empty(LayoutRequests(server));
        await Assert.ThrowsAsync<InvalidOperationException>(() => history.ChangeAsync(new LayoutChange("No such scene", "Move")
        {
            Transforms = [new(camera.Id, camera.Transform with { PositionX = 5 })],
        }, ct));
    }

    [Fact]
    public async Task NudgesCloseTogetherAreOneStep()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await NudgeAsync(studio, history, 1, ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await NudgeAsync(studio, history, 1, ct);
        _time.Advance(TimeSpan.FromSeconds(1));
        await NudgeAsync(studio, history, 10, ct);
        Assert.Equal(12, X(server, "Camera"));

        // A pause starts a new step.
        _time.Advance(TimeSpan.FromSeconds(2));
        await NudgeAsync(studio, history, 1, ct);

        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(12, X(server, "Camera"));
        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Camera"));
        Assert.Null(history.PeekUndo("Scene"));
    }

    [Fact]
    public async Task NudgingBackToTheStartLeavesNothingToUndo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await NudgeAsync(studio, history, 1, ct);
        await NudgeAsync(studio, history, -1, ct);

        Assert.Null(history.PeekUndo("Scene"));
        Assert.False(await history.UndoAsync("Scene", ct));
    }

    [Fact]
    public async Task UndoneNudgeDoesNotSwallowTheNextOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await NudgeAsync(studio, history, 5, ct);
        await history.UndoAsync("Scene", ct);
        await history.RedoAsync("Scene", ct);
        await NudgeAsync(studio, history, 5, ct);

        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(5, X(server, "Camera"));
    }

    [Fact]
    public async Task NewChangeEmptiesRedo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await MoveAsync(studio, history, "Camera", 100, ct);
        await history.UndoAsync("Scene", ct);
        Assert.NotNull(history.PeekRedo("Scene"));

        await MoveAsync(studio, history, "Title", 300, ct);

        Assert.Null(history.PeekRedo("Scene"));
        Assert.False(await history.RedoAsync("Scene", ct));
    }

    [Fact]
    public async Task UndoStepsOverThingsThatWereDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await MoveAsync(studio, history, "Title", 300, ct);
        await MoveAsync(studio, history, "Camera", 100, ct);
        await studio.RemoveItemAsync("Scene", Find(studio, "Camera").Id, ct);

        // The camera's step has nothing left to move: it greys out, and the next press takes the title's.
        Assert.False(await history.UndoAsync("Scene", ct));
        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Title"));
        Assert.Null(history.PeekUndo("Scene"));
        Assert.Equal("Move Title", history.PeekRedo("Scene")?.Description);
    }

    [Fact]
    public async Task AChangeThatWasAlreadyPutBackEndsThePress()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await MoveAsync(studio, history, "Title", 300, ct);
        await MoveAsync(studio, history, "Camera", 100, ct);
        var camera = Find(studio, "Camera");
        await studio.SetTransformAsync("Scene", camera.Id, camera.Transform with { PositionX = 0 }, ct);

        // The press ends at the change it names; it never reaches past it to an older one.
        Assert.False(await history.UndoAsync("Scene", ct));
        Assert.Equal(300, X(server, "Title"));
        Assert.Equal("Move Title", history.PeekUndo("Scene")?.Description);
        Assert.True(await history.UndoAsync("Scene", ct));

        Assert.Equal(0, X(server, "Title"));
        Assert.Null(history.PeekUndo("Scene"));
        Assert.Equal("Move Title", history.PeekRedo("Scene")?.Description);
        Assert.True(await history.RedoAsync("Scene", ct));
        Assert.True(await history.RedoAsync("Scene", ct));
        Assert.Equal(300, X(server, "Title"));
        Assert.Equal(100, X(server, "Camera"));
    }

    [Fact]
    public async Task FrontToBackOrderCanBeUndone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var ids = BottomUpIds(studio);
        var background = Find(studio, "Background");

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Bring to front")
        {
            BottomFirst = [ids[1], ids[2], ids[0]],
            Transforms = [new(background.Id, background.Transform with { ScaleX = 0.5, ScaleY = 0.5 })],
        }, ct));
        Assert.Equal(["Camera", "Title", "Background"], BottomUp(server));
        Assert.Equal(0.5, (double?)Item(server, "Background").Transform["scaleX"]);

        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(["Background", "Camera", "Title"], BottomUp(server));
        Assert.Equal(1, (double?)Item(server, "Background").Transform["scaleX"]);

        Assert.True(await history.RedoAsync("Scene", ct));
        Assert.Equal(["Camera", "Title", "Background"], BottomUp(server));
    }

    [Fact]
    public async Task OrderChangeOnItsOwnCanBeUndoneUnlessItWasPutBackAnotherWay()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var ids = BottomUpIds(studio);

        Assert.True(await history.ChangeAsync(new LayoutChange("Scene", "Send to back") { BottomFirst = [ids[2], ids[0], ids[1]] }, ct));
        Assert.Equal(["Title", "Background", "Camera"], BottomUp(server));
        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(["Background", "Camera", "Title"], BottomUp(server));
        Assert.True(await history.RedoAsync("Scene", ct));
        Assert.Equal(["Title", "Background", "Camera"], BottomUp(server));

        // Someone put it back some other way: Ctrl+Z has nothing left to do.
        await studio.SetItemOrderAsync("Scene", ids, ct);
        Assert.False(await history.UndoAsync("Scene", ct));
        Assert.Equal("Send to back", history.PeekRedo("Scene")?.Description);
    }

    [Fact]
    public async Task UndoWaitsForMovesStillBeingSent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var camera = Find(studio, "Camera");
        var moved = camera.Transform with { PositionX = 100 };
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = Task.Run(async () =>
        {
            await go.Task;
            await studio.SetTransformAsync("Scene", camera.Id, moved, ct);
        }, ct);

        using (history.AddPendingFlush(() => sending))
        {
            // A drag records its step when it sends the last move, before that move lands.
            history.Record(LayoutStep.Moved("Scene", "Move Camera", [camera], [new ObsItemTransform(camera.Id, moved)]));
            var undoing = history.UndoAsync("Scene", ct);
            await Task.Delay(100, ct);
            Assert.False(undoing.IsCompleted);

            go.SetResult();
            Assert.True(await undoing);
        }

        Assert.Equal(0, X(server, "Camera"));
    }

    [Fact]
    public async Task FailedUndoKeepsTheStepForARetry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);

        await MoveAsync(studio, history, "Camera", 100, ct);
        server.FailRequestType = "SetSceneItemTransform";
        Assert.False(await history.UndoAsync("Scene", ct));
        Assert.Equal(100, X(server, "Camera"));

        // A passing failure keeps the step available for a retry.
        Assert.NotNull(history.PeekUndo("Scene"));
        server.FailRequestType = null;
        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Camera"));
    }

    [Fact]
    public async Task ChangeMadeWhileUndoingMeansTheUndoCannotBeRedone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        await history.ChangeAsync(new LayoutChange("Scene", "Line up")
        {
            Transforms = [new(camera.Id, camera.Transform with { PositionX = 100 }), new(title.Id, title.Transform with { PositionX = 200 })],
        }, ct);

        Task<bool> undoing;
        using (var hold = server.HoldNextBatch("SetSceneItemTransform"))
        {
            undoing = history.UndoAsync("Scene", ct);
            await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var background = Find(studio, "Background");
            history.Record(LayoutStep.Moved("Scene", "Move Background", [background], [new ObsItemTransform(background.Id, background.Transform with { PositionX = 50 })]));
        }

        Assert.True(await undoing);
        Assert.Null(history.PeekRedo("Scene"));
        Assert.Equal("Move Background", history.PeekUndo("Scene")?.Description);
    }

    [Fact]
    public async Task OnlyTheNewestHundredStepsAreKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        var camera = Find(studio, "Camera");
        for (var step = 1; step <= LayoutHistory.MaxSteps + 1; step++)
        {
            var before = camera with { Transform = camera.Transform with { PositionX = step - 1 } };
            history.Record(LayoutStep.Moved("Scene", $"Step {step}", [before], [new ObsItemTransform(camera.Id, camera.Transform with { PositionX = step })]));
        }

        var undone = 0;
        while (await history.UndoAsync("Scene", ct)) undone++;

        Assert.Equal(LayoutHistory.MaxSteps, undone);
        Assert.Equal(1, X(server, "Camera"));
    }

    [Fact]
    public async Task HistoryIsForgottenWhenTheVideoEngineDisconnects()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        await MoveAsync(studio, history, "Camera", 100, ct);

        await controller.DisconnectAsync();
        await WaitUntilAsync(() => !studio.State.Connected && history.PeekUndo("Scene") is null, ct);
    }

    [Fact]
    public async Task HistoryOfADeletedSceneIsForgotten()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(s =>
        {
            s.AddScene("Scene 2");
            s.AddInput("Other", "image_source", new JsonObject(), "Scene 2");
            s.ProgramScene = "Scene";
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        await MoveAsync(studio, history, "Camera", 100, ct);
        await MoveAsync(studio, history, "Other", 100, ct, "Scene 2");
        Assert.NotNull(history.PeekUndo("Scene 2"));

        await studio.RemoveSceneAsync("Scene 2", ct);
        await WaitUntilAsync(() => history.PeekUndo("Scene 2") is null, ct);

        Assert.Equal("Move Camera", history.PeekUndo("Scene")?.Description);
    }

    [Fact]
    public async Task RenamedSourceCanStillBeUndone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        await MoveAsync(studio, history, "Camera", 100, ct);

        await studio.RenameSourceAsync("Camera", "Face cam", ct);
        await WaitUntilAsync(() => studio.State.FindScene("Scene")!.Contains("Face cam"), ct);

        Assert.True(await history.UndoAsync("Scene", ct));
        Assert.Equal(0, X(server, "Face cam"));
    }

    [Fact]
    public async Task ReusedItemNumberIsNotUndoneOntoSomethingElse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(s =>
        {
            s.AddScene("Scene 2");
            s.AddInput("Other", "image_source", new JsonObject(), "Scene 2");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var history = Create(studio);
        await MoveAsync(studio, history, "Camera", 100, ct);

        // The scene was emptied and filled again in OBS, and the camera's number now belongs to another picture.
        server.ChangeQuietly(() => Item(server, "Camera").SourceName = "Other");
        await studio.RefreshAsync(ct);
        Assert.True(studio.State.FindScene("Scene")!.Contains("Other"));

        Assert.False(await history.UndoAsync("Scene", ct));
        Assert.Equal(100, X(server, "Other"));
        Assert.Null(history.PeekUndo("Scene"));
    }

    [Fact]
    public async Task Layout_steps_sit_in_the_global_history_between_changes_from_other_areas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var global = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => studio.SessionGeneration);
        using var history = new LayoutHistory(studio, _time, NullLogger<LayoutHistory>.Instance, null, global);
        var log = new List<string>();

        await MoveAsync(studio, history, "Title", 300, ct);
        global.Record(new DelegateEntry("Renamed a goal", "widgets", _ => { log.Add("goal"); return Task.CompletedTask; }));
        await MoveAsync(studio, history, "Camera", 100, ct);

        Assert.Equal(["Move Camera", "Renamed a goal", "Move Title"], global.UndoItems.Select(i => i.Description));

        Assert.True((await global.UndoAsync(ct)).Done);
        Assert.Equal(0, X(server, "Camera"));
        Assert.Equal(300, X(server, "Title"));
        Assert.True((await global.UndoAsync(ct)).Done);
        Assert.Equal(["goal"], log);
        Assert.True((await global.UndoAsync(ct)).Done);
        Assert.Equal(0, X(server, "Title"));

        Assert.True((await global.RedoAsync(ct)).Done);
        Assert.Equal(300, X(server, "Title"));
    }
    private LayoutHistory Create(IObsStudio studio) => new(studio, _time, NullLogger<LayoutHistory>.Instance);

    private static double? X(FakeObsServer server, string sourceName, string sceneName = "Scene") => (double?)Item(server, sourceName, sceneName).Transform["positionX"];

    private static int[] BottomUpIds(IObsStudio studio) => studio.State.FindScene("Scene")!.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();

    /// <summary>Moves something the way a drag does: record the step, then send the move.</summary>
    private static async Task MoveAsync(IObsStudio studio, ILayoutHistory history, string sourceName, double x, CancellationToken ct, string sceneName = "Scene")
    {
        var item = Find(studio, sourceName, sceneName);
        var moved = item.Transform with { PositionX = x };
        history.Record(LayoutStep.Moved(sceneName, $"Move {sourceName}", [item], [new ObsItemTransform(item.Id, moved)]));
        await studio.SetTransformAsync(sceneName, item.Id, moved, ct);
    }

    private static async Task NudgeAsync(IObsStudio studio, ILayoutHistory history, double dx, CancellationToken ct)
    {
        var item = Find(studio, "Camera");
        var moved = item.Transform with { PositionX = item.Transform.PositionX + dx };
        history.Record(LayoutStep.Moved("Scene", "Nudge", [item], [new ObsItemTransform(item.Id, moved)]), $"nudge:{item.Id}");
        await studio.SetTransformAsync("Scene", item.Id, moved, ct);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition() && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(20, ct);
        }

        Assert.True(condition());
    }
}
