using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class FaceLookEditorModelTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-look-model-" + Guid.NewGuid().ToString("N"));
    private readonly List<JsonObject> _sent = [];
    private readonly List<(string Filter, bool On)> _toggled = [];
    private readonly UndoHistory _history;
    private readonly EngineChanges _changes;
    private readonly FaceLookLibrary _library;
    private readonly FaceLookEditorModelFactory _factory;
    private Exception? _sendFails;

    public FaceLookEditorModelTests()
    {
        var studio = StubInterface.Create<IObsStudio>();
        StubInterface.Of(studio)
            .On(nameof(IObsStudio.SetSourceFilterSettingsAsync), a =>
            {
                if (_sendFails is { } ex)
                {
                    return Task.FromException(ex);
                }

                lock (_sent) _sent.Add((JsonObject)((JsonObject)a[2]!).DeepClone());
                return Task.CompletedTask;
            })
            .On(nameof(IObsStudio.SetSourceFilterEnabledAsync), a =>
            {
                lock (_toggled) _toggled.Add(((string)a[1]!, (bool)a[2]!));
                return Task.CompletedTask;
            });
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        _history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, () => 1);
        _changes = new EngineChanges(studio, _history, new EngineMap(() => 1));
        _library = new FaceLookLibrary(paths, NullLogger<FaceLookLibrary>.Instance, _time);
        _factory = new FaceLookEditorModelFactory(
            studio, _library, _changes, new FaceLookLibraryChanges(_library, _history), _history, new TestSettings(),
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    }

    public ValueTask DisposeAsync()
    {
        _history.Dispose();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }

    private FaceLookEditorModel Open(bool enabled = true)
    {
        var look = FaceLookPresets.Create(FaceLookFilter.StarterPreset)!;
        var settings = JsonSerializer.SerializeToElement(FaceLookFilter.Settings(look, FaceLookFilter.DefaultSteadiness, FaceLookFilter.DefaultRate));
        return _factory.Create("Cam", "Makeup", settings, enabled);
    }

    private static void Save(FaceLookEditorModel model, string name)
    {
        model.OpenSave();
        model.ChangeName(name);
        model.SubmitName();
    }

    private async Task SentAsync(int count)
    {
        for (var i = 0; i < 200; i++)
        {
            lock (_sent)
            {
                if (_sent.Count >= count) return;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("The look never reached the engine.");
    }

    [Fact]
    public async Task Switching_off_holding_the_camera_back_is_shown_and_sent_and_the_look_is_kept()
    {
        await using var model = Open();
        Assert.True(model.State.HoldBack);

        model.ChangeHoldBack(false);

        Assert.False(model.State.HoldBack);
        await SentAsync(1);
        lock (_sent)
        {
            var sent = JsonSerializer.SerializeToElement(_sent[^1]);
            Assert.False(FaceLookFilter.HoldBackFrom(sent));
            Assert.Equal(FaceLookFilter.StarterPreset, FaceLookFilter.LookFrom(sent).Name);
        }
    }

    [Fact]
    public async Task A_change_is_shown_sent_to_the_engine_and_recorded_as_one_undoable_entry()
    {
        await using var model = Open();

        model.ChangeStrength(80);
        model.ChangeStrength(90);

        Assert.Equal(0.9, model.State.Look.Intensity, 3);
        // The sender may fold the two changes into one send, so wait for any send instead of a count.
        await SentAsync(1);

        await model.DisposeAsync();
        Assert.Single(_history.UndoItems);
        lock (_sent)
        {
            Assert.NotEmpty(_sent);
            var last = FaceLookFilter.LookFrom(JsonSerializer.SerializeToElement(_sent[^1]));
            Assert.Equal(0.9, last.Intensity, 3);
        }
    }

    [Fact]
    public async Task Undo_reports_the_look_to_the_page_without_holding_the_models_lock()
    {
        await using var model = Open();
        model.ChangeStrength(70);
        await SentAsync(1);

        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SettingsChanged = _ =>
        {
            // A handler on another thread reads State, as a redraw does; it must not wait for the replay to finish.
            var reader = Task.Run(() => model.State);
            read.TrySetResult(reader.Wait(TimeSpan.FromSeconds(2)));
        };

        var undo = Task.Run(() => _history.UndoAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(await read.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await undo;
    }

    [Fact]
    public async Task A_look_put_back_by_undo_is_shown_but_one_for_another_effect_is_ignored()
    {
        await using var model = Open();
        var before = model.State.Look.Intensity;
        model.ChangeStrength(70);
        await SentAsync(1);

        var other = new JsonObject { ["strength"] = 0.1 };
        _changes.RecordLookEdit("Cam", "Other", new JsonObject { ["strength"] = 0.2 }, other, "Changed", "strength");
        var replay = (await _history.UndoAsync(TestContext.Current.CancellationToken));
        Assert.True(replay.Done, replay.ToString());
        Assert.Equal(0.7, model.State.Look.Intensity, 3);

        replay = await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.True(replay.Done, replay.ToString());

        Assert.Equal(before, model.State.Look.Intensity, 3);
    }

    [Fact]
    public async Task Saving_names_the_look_closes_the_name_box_and_lists_it_as_the_one_in_use()
    {
        await using var model = Open();

        model.OpenSave();
        Assert.Equal(FaceLookNameMode.Save, model.State.NameMode);
        Assert.Equal((FaceLookFocus.Name, (string?)null), model.TakeFocus());
        model.ChangeName("Glam night");
        model.SubmitName();

        var state = model.State;
        Assert.Equal(FaceLookNameMode.None, state.NameMode);
        Assert.Equal("Glam night", Assert.Single(state.Saved).Name);
        Assert.Equal(state.Saved[0].Id, state.ActiveSavedId);
        Assert.Equal(FaceLookFocus.SaveButton, model.TakeFocus().Target);
        Assert.Equal(FaceLookFocus.None, model.TakeFocus().Target);
    }

    [Fact]
    public async Task An_empty_name_is_refused_with_a_reason()
    {
        await using var model = Open();

        model.OpenSave();
        model.ChangeName("   ");
        model.SubmitName();

        Assert.Equal(FaceLookNameMode.Save, model.State.NameMode);
        Assert.NotNull(model.State.NameProblem);
    }

    [Fact]
    public async Task A_saved_look_is_renamed_and_deleted_from_its_menu_but_not_renamed_to_another_ones_name()
    {
        await using var model = Open();
        Save(model, "Glam");
        Save(model, "Soft");
        var soft = model.State.Saved.Single(s => s.Name == "Soft");

        model.PickMenu("rename:" + soft.Id);
        Assert.Equal((FaceLookNameMode.Rename, "Soft"), (model.State.NameMode, model.State.NameText));
        model.ChangeName("GLAM");
        model.SubmitName();
        Assert.Equal(FaceLookWords.NameTaken, model.State.NameProblem);
        model.ChangeName("Soft glow");
        model.SubmitName();
        Assert.Equal(FaceLookNameMode.None, model.State.NameMode);
        Assert.Equal(["Glam", "Soft glow"], model.State.Saved.Select(s => s.Name));

        model.PickMenu("delete:" + soft.Id);
        Assert.Equal("Glam", Assert.Single(model.State.Saved).Name);
        model.PickMenu("use:" + soft.Id);
        Assert.Equal(FaceLookWords.NotThere, model.State.Problem);
    }

    [Fact]
    public async Task Show_without_turns_the_effect_off_and_closing_puts_it_back_on()
    {
        await using var model = Open();
        var told = new List<bool>();
        model.EnabledChanged = told.Add;

        await model.ToggleCompareAsync();
        Assert.True(model.State.DisabledByCompare);
        Assert.False(model.State.Enabled);

        await model.RestoreAfterCompareAsync();

        Assert.True(model.State.Enabled);
        Assert.False(model.State.DisabledByCompare);
        Assert.Equal([false, true], told);
        Assert.Equal([("Makeup", false), ("Makeup", true)], _toggled);
    }

    [Fact]
    public async Task A_change_while_comparing_off_switches_the_effect_back_on()
    {
        await using var model = Open();
        await model.ToggleCompareAsync();

        model.ChangeStrength(60);
        for (var i = 0; i < 200 && !model.State.Enabled; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(model.State.Enabled);
        Assert.False(model.State.DisabledByCompare);
    }

    [Fact]
    public async Task A_list_that_fails_on_a_change_while_comparing_off_still_gets_the_effect_back_on()
    {
        var model = Open();
        try
        {
            await model.ToggleCompareAsync();
            model.SettingsChanged = _ => throw new InvalidOperationException("The list broke.");

            Assert.Throws<InvalidOperationException>(() => model.ChangeStrength(60));
            await model.RestoreAfterCompareAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.True(model.State.Enabled);
            Assert.False(model.State.DisabledByCompare);
            Assert.Equal([("Makeup", false), ("Makeup", true)], _toggled);
        }
        finally
        {
            // A comparison that never started would keep the editor from closing, so this doesn't wait for it forever.
            await model.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task The_list_switching_the_effect_off_wins_over_show_without()
    {
        await using var model = Open();

        model.FollowList(false);

        Assert.False(model.State.Enabled);
        Assert.False(model.State.DisabledByCompare);
    }

    [Fact]
    public async Task A_look_the_engine_refused_shows_a_plain_problem_and_clears_when_the_next_one_arrives()
    {
        await using var model = Open();
        _sendFails = new InvalidOperationException("no");
        model.ChangeStrength(50);
        for (var i = 0; i < 200 && model.State.Problem is null; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(model.State.Problem);

        _sendFails = null;
        model.ChangeStrength(55);
        await SentAsync(1);
        for (var i = 0; i < 200 && model.State.Problem is not null; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Null(model.State.Problem);
    }

    [Fact]
    public async Task Each_editor_gets_its_own_element_ids()
    {
        await using var one = Open();
        await using var two = Open();

        Assert.NotEqual(one.Uid, two.Uid);
        Assert.StartsWith("look", one.Uid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_change_redraws_even_one_that_changes_nothing()
    {
        await using var model = Open();
        var raised = 0;
        model.Changed += (_, _) => Interlocked.Increment(ref raised);

        model.DismissFeedback();
        model.DismissFeedback();

        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Once_disposed_the_editor_ignores_looks_put_back_and_changes_in_the_library()
    {
        var model = Open();
        var raised = 0;
        model.Changed += (_, _) => Interlocked.Increment(ref raised);
        await model.DisposeAsync();
        var seen = raised;

        _changes.RecordLookEdit("Cam", "Makeup", new JsonObject { ["strength"] = 0.2 }, new JsonObject { ["strength"] = 0.3 }, "Changed", "strength");
        await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.Equal(seen, raised);
    }
}
