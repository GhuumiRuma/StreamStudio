using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.FaceLooks;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.History;

/// <summary>Makeup looks: edits become entries (merged per setting), and "My looks" saves, renames and deletes can be undone.</summary>
[Collection("ObsStudioService static timing")]
public sealed class FaceLookHistoryTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-look-history-" + Guid.NewGuid().ToString("N"));
    private long _session = 1;

    public FaceLookHistoryTests() => ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Rig(FakeObsServer server, ObsController controller, ObsStudioService studio, UndoHistory history, EngineChanges changes) : IAsyncDisposable
    {
        public FakeObsServer Server { get; } = server;
        public UndoHistory History { get; } = history;
        public EngineChanges Changes { get; } = changes;
        public JsonObject Look => Server.Inputs["Cam"].Filters[0].Settings;

        public async ValueTask DisposeAsync()
        {
            History.Dispose();
            studio.Dispose();
            await controller.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    private async Task<Rig> RigAsync()
    {
        var server = await StartAsync(s =>
        {
            s.AddScene("Main");
            var cam = s.AddInput("Cam", "dshow_input", new JsonObject(), "Main");
            cam.Filters.Add(new FakeObsServer.FakeFilter("Makeup", "blur_filter", new JsonObject { ["strength"] = 0.5, ["rate"] = 4 }));
        });
        var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        var studio = await StudioAsync(controller);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => Interlocked.Read(ref _session));
        return new Rig(server, controller, studio, history, new EngineChanges(studio, history, new EngineMap(() => Interlocked.Read(ref _session)), null, null, null));
    }

    private static JsonObject Look(double strength, int rate) => new() { ["strength"] = strength, ["rate"] = rate };

    private static void Done(HistoryResult r) => Assert.True(r.Done, r.ToString());

    private async Task Apply(Rig rig, JsonObject before, JsonObject after, string? field, string description = "Changed your makeup look")
    {
        rig.Look["strength"] = after["strength"]!.DeepClone();
        rig.Look["rate"] = after["rate"]!.DeepClone();
        rig.Changes.RecordLookEdit("Cam", "Makeup", before, after, description, field);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Dragging_one_look_setting_is_one_entry_that_undoes_to_the_first_value_and_redoes_to_the_last()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();
        var replayed = new List<JsonObject>();
        rig.Changes.LookReplayed += (_, e) => replayed.Add(e.Settings);

        await Apply(rig, Look(0.5, 4), Look(0.6, 4), "strength");
        await Apply(rig, Look(0.6, 4), Look(0.8, 4), "strength");
        Assert.Single(rig.History.UndoItems);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(0.5, (double?)rig.Look["strength"]);
        Assert.Equal(0.5, (double?)replayed[^1]["strength"]);
        Done(await rig.History.RedoAsync(ct));
        Assert.Equal(0.8, (double?)rig.Look["strength"]);
        Assert.Equal(0.8, (double?)replayed[^1]["strength"]);
    }

    [Fact]
    public async Task Different_look_settings_are_different_entries()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RigAsync();

        await Apply(rig, Look(0.5, 4), Look(0.9, 4), "strength");
        await Apply(rig, Look(0.9, 4), Look(0.9, 8), "rate");
        Assert.Equal(2, rig.History.UndoItems.Count);

        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(4, (int?)rig.Look["rate"]);
        Assert.Equal(0.9, (double?)rig.Look["strength"]);
        Done(await rig.History.UndoAsync(ct));
        Assert.Equal(0.5, (double?)rig.Look["strength"]);
    }

    [Fact]
    public async Task A_look_change_greys_when_the_video_engine_session_changes()
    {
        await using var rig = await RigAsync();
        await Apply(rig, Look(0.5, 4), Look(0.9, 4), null, "Used the look “Glam”");

        Interlocked.Exchange(ref _session, 2);
        rig.History.EngineSessionMayHaveChanged();

        Assert.False(rig.History.UndoItems[0].Available);
    }

    private (FaceLookLibrary Library, FaceLookLibraryChanges Changes, UndoHistory History) Library()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var library = new FaceLookLibrary(paths, NullLogger<FaceLookLibrary>.Instance, _time);
        var history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, null);
        return (library, new FaceLookLibraryChanges(library, history), history);
    }

    private static FaceLook Named(string name, string preset)
    {
        var look = FaceLookPresets.Create(preset)!;
        look.Name = name;
        return look;
    }

    [Fact]
    public async Task Saving_a_look_undoes_by_removing_it_and_redoes_by_bringing_it_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var (library, changes, history) = Library();
        using var _ = history;

        var saved = changes.Save(Named("Date night", "Glam"))!;
        Assert.Single(library.Looks);

        Done(await history.UndoAsync(ct));
        Assert.Empty(library.Looks);
        Done(await history.RedoAsync(ct));
        Assert.Equal(saved.Id, Assert.Single(library.Looks).Id);
    }

    [Fact]
    public async Task Saving_over_a_look_with_the_same_name_undoes_to_the_old_look()
    {
        var ct = TestContext.Current.CancellationToken;
        var (library, changes, history) = Library();
        using var _ = history;
        changes.Save(Named("Date night", "Glam"));
        var old = library.Looks[0].LookJson;

        changes.Save(Named("Date night", "Studio"));
        Assert.NotEqual(old, library.Looks[0].LookJson);

        Done(await history.UndoAsync(ct));
        Assert.Single(library.Looks);
        Assert.True(library.Looks[0].ToLook().SameSettingsAs(FaceLookPresets.Create("Glam")!));
        Done(await history.RedoAsync(ct));
        Assert.True(library.Looks[0].ToLook().SameSettingsAs(FaceLookPresets.Create("Studio")!));
    }

    [Fact]
    public async Task Renaming_a_look_undoes_and_redoes_and_a_taken_name_is_a_retryable_refusal()
    {
        var ct = TestContext.Current.CancellationToken;
        var (library, changes, history) = Library();
        using var _ = history;
        var one = changes.Save(Named("One", "Glam"))!;
        changes.Save(Named("Two", "Studio"));

        Assert.True(changes.Rename(one.Id, "Uno"));
        Assert.Equal("Uno", library.Looks[0].Name);
        Done(await history.UndoAsync(ct));
        Assert.Equal("One", library.Looks[0].Name);
        Done(await history.RedoAsync(ct));
        Assert.Equal("Uno", library.Looks[0].Name);

        library.Rename(library.Looks[1].Id, "One");
        var undone = await history.UndoAsync(ct);
        Assert.False(undone.Done);
        Assert.Equal("Uno", library.Looks[0].Name);
    }

    [Fact]
    public async Task Deleting_a_look_keeps_its_data_and_undo_puts_it_back_in_its_place()
    {
        var ct = TestContext.Current.CancellationToken;
        var (library, changes, history) = Library();
        using var _ = history;
        changes.Save(Named("One", "Glam"));
        var two = changes.Save(Named("Two", "Studio"))!;
        changes.Save(Named("Three", "Natural"));

        Assert.NotNull(changes.Delete(two.Id));
        Assert.Equal(["One", "Three"], library.Looks.Select(l => l.Name));

        Done(await history.UndoAsync(ct));
        Assert.Equal(["One", "Two", "Three"], library.Looks.Select(l => l.Name));
        Assert.Equal(two.Id, library.Looks[1].Id);
        Assert.True(library.Looks[1].ToLook().SameSettingsAs(FaceLookPresets.Create("Studio")!));
        Done(await history.RedoAsync(ct));
        Assert.Equal(["One", "Three"], library.Looks.Select(l => l.Name));
    }

    [Fact]
    public async Task A_look_opened_from_a_file_undoes_by_removing_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var (library, changes, history) = Library();
        using var _ = history;

        Assert.NotNull(changes.Add(Named("From a friend", "Glam")));
        Assert.Single(library.Looks);
        Done(await history.UndoAsync(ct));
        Assert.Empty(library.Looks);
        Done(await history.RedoAsync(ct));
        Assert.Equal("From a friend", Assert.Single(library.Looks).Name);
    }
}
