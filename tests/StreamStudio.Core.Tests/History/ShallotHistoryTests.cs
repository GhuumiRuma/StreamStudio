using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.History;

/// <summary>Edits in ShallotStudio are undoable steps; live controls aren't; private scripts never reach the history words.</summary>
public sealed class ShallotHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-shallot-history-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly UndoHistory _history;
    private readonly ShallotService _shallot;
    private readonly FakeRecorder _recorder = new();
    private readonly AppPaths _paths;

    public ShallotHistoryTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _paths.EnsureCreated();
        _history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, null);
        _shallot = new ShallotService(_paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance, _history, _recorder);
        _shallot.Update(state => state.Rundown.Clear());
    }

    public void Dispose()
    {
        _shallot.Dispose();
        _history.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    private ShallotRundownItem Seed(string slug)
    {
        _shallot.Update(state =>
        {
            state.Rundown.Add(new ShallotRundownItem { Slug = "First", Script = "first words" });
            state.Rundown.Add(new ShallotRundownItem { Slug = slug, Script = "PRIVATE SCRIPT", RecordingPath = @"C:\takes\lead.mp4" });
            state.Rundown.Add(new ShallotRundownItem { Slug = "Last" });
        });
        return _shallot.Current.Rundown.Single(x => x.Slug == slug);
    }

    private (string FirstEditionId, string SecondEditionId, string FirstStoryId, string SecondStoryId) SeedTwoEditions()
    {
        var firstEditionId = _shallot.Current.ActiveEditionId!;
        var firstStory = new ShallotRundownItem { Slug = "Morning lead" };
        _shallot.Update(state =>
        {
            state.BroadcastName = "Morning edition";
            state.Rundown.Add(firstStory);
            state.SelectedRundownId = firstStory.Id;
        });

        var secondEditionId = "";
        var secondStory = new ShallotRundownItem { Slug = "Evening lead" };
        _shallot.Update(state =>
        {
            var edition = ShallotEditionEdits.Add(state, "Evening edition");
            secondEditionId = edition.Id;
            state.Rundown.Add(secondStory);
            state.SelectedRundownId = secondStory.Id;
        });

        return (firstEditionId, secondEditionId, firstStory.Id, secondStory.Id);
    }

    [Fact]
    public async Task Removing_a_story_undoes_with_its_script_and_take_path_and_redoes()
    {
        var item = Seed("Lead story");
        var index = _shallot.Current.Rundown.IndexOf(item);
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, item.Id, index));
        Assert.Equal("Removed “Lead story” from the rundown", _history.NextUndo!.Description);

        Assert.True((await _history.UndoAsync()).Done);
        var back = _shallot.Current.Rundown.Single(x => x.Id == item.Id);
        Assert.Equal("PRIVATE SCRIPT", back.Script);
        Assert.Equal(@"C:\takes\lead.mp4", back.RecordingPath);
        Assert.Equal(index, _shallot.Current.Rundown.IndexOf(back));
        Assert.Equal(item.Id, _shallot.Current.SelectedRundownId);

        Assert.True((await _history.RedoAsync()).Done);
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Id == item.Id);
    }

    [Fact]
    public async Task Story_removal_undoes_and_redoes_in_its_own_edition_after_switching_editions()
    {
        var setup = SeedTwoEditions();
        _shallot.Update(state => ShallotEditionEdits.Activate(state, setup.FirstEditionId));
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, setup.FirstStoryId, 0));
        _shallot.Update(state => ShallotEditionEdits.Activate(state, setup.SecondEditionId));

        Assert.True((await _history.UndoAsync()).Done);
        Assert.Equal(setup.SecondEditionId, _shallot.Current.ActiveEditionId);
        Assert.Equal(setup.SecondStoryId, Assert.Single(_shallot.Current.Rundown).Id);
        var firstEdition = _shallot.Current.Editions.Single(edition => edition.Id == setup.FirstEditionId);
        Assert.Equal(setup.FirstStoryId, Assert.Single(firstEdition.Rundown).Id);
        Assert.Equal(setup.FirstStoryId, firstEdition.SelectedRundownId);
        Assert.Equal(setup.SecondStoryId, Assert.Single(_shallot.Current.Editions.Single(edition => edition.Id == setup.SecondEditionId).Rundown).Id);

        Assert.True((await _history.RedoAsync()).Done);
        Assert.Equal(setup.SecondEditionId, _shallot.Current.ActiveEditionId);
        Assert.Equal(setup.SecondStoryId, Assert.Single(_shallot.Current.Rundown).Id);
        firstEdition = _shallot.Current.Editions.Single(edition => edition.Id == setup.FirstEditionId);
        Assert.Empty(firstEdition.Rundown);
        Assert.Null(firstEdition.SelectedRundownId);
        Assert.Equal(setup.SecondStoryId, Assert.Single(_shallot.Current.Editions.Single(edition => edition.Id == setup.SecondEditionId).Rundown).Id);
    }

    [Fact]
    public async Task Story_edits_undo_and_redo_in_their_own_edition_after_switching_editions()
    {
        var setup = SeedTwoEditions();
        _shallot.Update(state => ShallotEditionEdits.Activate(state, setup.FirstEditionId));
        _shallot.Edit(state => state.Rundown.Single(item => item.Id == setup.FirstStoryId).Slug = "Updated morning lead");
        _shallot.Update(state => ShallotEditionEdits.Activate(state, setup.SecondEditionId));

        Assert.True((await _history.UndoAsync()).Done);
        Assert.Equal("Morning lead", _shallot.Current.Editions.Single(edition => edition.Id == setup.FirstEditionId).Rundown.Single().Slug);
        Assert.Equal("Evening lead", Assert.Single(_shallot.Current.Rundown).Slug);

        Assert.True((await _history.RedoAsync()).Done);
        Assert.Equal("Updated morning lead", _shallot.Current.Editions.Single(edition => edition.Id == setup.FirstEditionId).Rundown.Single().Slug);
        Assert.Equal("Evening lead", Assert.Single(_shallot.Current.Rundown).Slug);
    }

    [Fact]
    public async Task A_take_recorded_after_undoing_a_removal_survives_redo_then_undo()
    {
        var item = Seed("Lead story");
        var index = _shallot.Current.Rundown.IndexOf(item);
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, item.Id, index));
        await _history.UndoAsync();

        // A live control saved a finished take, and a field history doesn't track, while the story was back.
        _shallot.Update(state =>
        {
            var story = state.Rundown.Single(x => x.Id == item.Id);
            story.RecordingPath = @"C:\takes\new-take.mp4";
            story.Refined = true;
        });

        await _history.RedoAsync();
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Id == item.Id);
        await _history.UndoAsync();

        var back = _shallot.Current.Rundown.Single(x => x.Id == item.Id);
        Assert.Equal(@"C:\takes\new-take.mp4", back.RecordingPath);
        Assert.True(back.Refined);
        Assert.Equal("PRIVATE SCRIPT", back.Script);
    }

    [Fact]
    public async Task Adding_a_story_undoes_and_redoes()
    {
        _shallot.Edit(state => state.Rundown.Add(new ShallotRundownItem { Slug = "Fresh" }));
        Assert.Equal("Added the story “Fresh”", _history.NextUndo!.Description);
        await _history.UndoAsync();
        Assert.Empty(_shallot.Current.Rundown);
        await _history.RedoAsync();
        Assert.Equal("Fresh", Assert.Single(_shallot.Current.Rundown).Slug);
    }

    [Fact]
    public async Task Removing_a_linked_script_undoes_with_its_text_and_rundown_link()
    {
        var story = Seed("Lead story");
        var script = new ShallotScript
        {
            Name = "Lead script",
            Sections = [new ShallotScriptSection { Text = "PRIVATE LINKED SCRIPT" }],
        };
        _shallot.Update(state =>
        {
            state.Scripts.Clear();
            state.Scripts.Add(script);
            state.Rundown.Single(item => item.Id == story.Id).ScriptId = script.Id;
            state.SelectedScriptId = script.Id;
        });

        _shallot.Edit(state => ShallotScriptEdits.Remove(state, script.Id));
        Assert.Null(_shallot.Current.SelectedScript);
        Assert.Null(_shallot.Current.Rundown.Single(item => item.Id == story.Id).ScriptId);
        Assert.Contains("Removed the script", _history.NextUndo!.Description);

        Assert.True((await _history.UndoAsync()).Done);
        var restored = _shallot.Current.Scripts.Single(item => item.Id == script.Id);
        Assert.Equal("PRIVATE LINKED SCRIPT", Assert.Single(restored.Sections).Text);
        Assert.Equal(script.Id, _shallot.Current.Rundown.Single(item => item.Id == story.Id).ScriptId);
        Assert.Equal(script.Id, _shallot.Current.SelectedScriptId);
    }

    [Fact]
    public async Task Removing_the_current_edition_undoes_to_that_edition_and_its_rundown()
    {
        _shallot.Edit(state => ShallotEditionEdits.Add(state, "Late edition"));
        var editionId = _shallot.Current.ActiveEditionId!;
        _shallot.Edit(state =>
        {
            var story = new ShallotRundownItem { Slug = "Late lead" };
            state.Rundown.Add(story);
            state.SelectedRundownId = story.Id;
        });

        _shallot.Edit(state => ShallotEditionEdits.Remove(state, editionId));
        Assert.NotEqual(editionId, _shallot.Current.ActiveEditionId);
        Assert.Contains("Removed the edition", _history.NextUndo!.Description);

        Assert.True((await _history.UndoAsync()).Done);
        Assert.Equal(editionId, _shallot.Current.ActiveEditionId);
        Assert.Equal("Late edition", _shallot.Current.BroadcastName);
        Assert.Equal("Late lead", Assert.Single(_shallot.Current.Rundown).Slug);
        Assert.NotNull(_shallot.Current.SelectedRundownId);
    }

    [Fact]
    public async Task Typing_in_one_field_is_one_step_and_two_fields_are_two()
    {
        Seed("Lead story");
        var id = _shallot.Current.Rundown[1].Id;
        foreach (var text in new[] { "a", "ab", "abc", "abcd", "abcde" })
        {
            _shallot.Edit(state => state.Rundown.Single(x => x.Id == id).Script = text);
            _time.Advance(TimeSpan.FromMilliseconds(200));
        }

        Assert.Single(_history.UndoItems);
        _shallot.Edit(state => state.Rundown.Single(x => x.Id == id).Slug = "Renamed");
        Assert.Equal(2, _history.UndoItems.Count);

        await _history.UndoAsync();
        await _history.UndoAsync();
        Assert.Equal("PRIVATE SCRIPT", _shallot.Current.Rundown.Single(x => x.Id == id).Script);
        Assert.Equal("Lead story", _shallot.Current.Rundown.Single(x => x.Id == id).Slug);
    }

    [Fact]
    public async Task A_setting_changed_again_since_is_left_alone_and_says_so()
    {
        _shallot.Edit(state => state.Graphics.TickerSpeed = 100);
        _shallot.Update(state => state.Graphics.TickerSpeed = 200);
        var result = await _history.UndoAsync();
        Assert.True(result.Done);
        Assert.Equal(200, _shallot.Current.Graphics.TickerSpeed);
    }

    [Fact]
    public async Task Switches_and_moves_record_plain_steps()
    {
        Seed("Lead story");
        _shallot.Edit(state => state.Graphics.UseTicker = true);
        Assert.Equal("Turned the ticker on", _history.NextUndo!.Description);
        var id = _shallot.Current.Rundown[1].Id;
        _shallot.Edit(state =>
        {
            state.SelectedRundownId = id;
            var item = state.Rundown[1];
            state.Rundown.RemoveAt(1);
            state.Rundown.Insert(0, item);
        });
        Assert.Equal("Moved “Lead story” up the rundown", _history.NextUndo!.Description);
        await _history.UndoAsync();
        Assert.Equal(id, _shallot.Current.Rundown[1].Id);
    }

    [Fact]
    public async Task Undo_and_redo_put_back_every_part_of_an_edit_and_keep_the_rest()
    {
        var item = Seed("Lead story");
        _shallot.Update(state =>
        {
            state.OnAirRundownId = item.Id;
            state.Graphics.TickerTextId = "ticker-text";
        });
        var before = Snapshot();

        _shallot.Edit(state =>
        {
            state.BroadcastName = "Evening news";
            state.Mode = ShallotMode.Live;
            state.TransitionName = "Cut";
            state.TransitionDurationMs = 900;
            state.Graphics.UseTicker = true;
            state.Graphics.TickerLines = ["Breaking"];
            state.Prompter.Mirrored = true;
            state.Prompter.FontSize = 60;
            var story = state.Rundown.Single(x => x.Id == item.Id);
            story.Headline = "A new headline";
            story.Script = "PRIVATE SCRIPT 3";
        });
        var after = Snapshot();

        Assert.True((await _history.UndoAsync()).Done);
        Assert.Equal(before, Snapshot());
        Assert.True((await _history.RedoAsync()).Done);
        Assert.Equal(after, Snapshot());
    }

    private string Snapshot() => System.Text.Json.JsonSerializer.Serialize(_shallot.Current, StudioJson.Wire);

    [Fact]
    public void Live_controls_and_bookkeeping_record_nothing()
    {
        var item = Seed("Lead story");
        _shallot.Update(state => { state.OnAirRundownId = item.Id; state.SelectedRundownId = item.Id; });
        _shallot.Update(state => state.Graphics.TickerTextId = "abc");
        _shallot.Update(state => state.Rundown[1].RecordingPath = @"C:\takes\other.mp4");
        _shallot.Edit(state => state.RecordingRundownId = item.Id);
        _shallot.Edit(state => state.Graphics.TickerStyledWith = ShallotThemes.ClassicId);
        Assert.Empty(_history.UndoItems);
    }

    [Fact]
    public async Task Changing_the_theme_or_the_slogan_is_one_plain_step_each()
    {
        _shallot.Edit(state => state.Graphics.Theme = ShallotThemes.ClassicId);
        Assert.Equal("Changed the news theme", _history.NextUndo!.Description);
        Assert.Equal("News", HistoryWords.AreaName(_history.NextUndo.Area));
        _shallot.Edit(state => state.Graphics.Slogan = "Filtered twice");
        Assert.Equal("Changed the slogan", _history.NextUndo!.Description);

        await _history.UndoAsync();
        await _history.UndoAsync();
        Assert.Equal((ShallotThemes.GlomerulusId, ShallotGraphics.DefaultSlogan), (_shallot.Current.Graphics.Theme, _shallot.Current.Graphics.Slogan));
    }

    [Fact]
    public async Task Undoing_an_add_or_remove_while_recording_is_blocked()
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Add(new ShallotRundownItem { Slug = "Extra" }));
        _shallot.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = @"C:\takes\now.mp4"; state.SelectedRundownId = item.Id; });
        _recorder.Set(new OfflineRecordingStatus(StreamRecordingPhase.Recording, @"C:\takes\now.mp4"));
        var result = await _history.UndoAsync();
        Assert.False(result.Done);
        Assert.Contains(_shallot.Current.Rundown, x => x.Slug == "Extra");
    }

    [Theory]
    [InlineData(StreamRecordingPhase.Starting)]
    [InlineData(StreamRecordingPhase.Recording)]
    [InlineData(StreamRecordingPhase.Finishing)]
    public async Task Undo_and_redo_of_adding_removing_or_moving_stories_wait_while_the_recorder_is_busy_even_before_a_story_is_bound(StreamRecordingPhase phase)
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Add(new ShallotRundownItem { Slug = "Extra" }));
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, item.Id, 1));
        _recorder.Set(new OfflineRecordingStatus(phase, @"C:\takes\now.mp4"));

        var undo = await _history.UndoAsync();
        Assert.False(undo.Done);
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Id == item.Id);

        _recorder.Set(new OfflineRecordingStatus());
        Assert.True((await _history.UndoAsync()).Done);
        _recorder.Set(new OfflineRecordingStatus(phase, @"C:\takes\now.mp4"));
        Assert.False((await _history.RedoAsync()).Done);
        Assert.Contains(_shallot.Current.Rundown, x => x.Id == item.Id);
    }

    [Fact]
    public async Task A_leftover_recording_link_with_the_recorder_idle_never_blocks_undo_or_redo()
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Add(new ShallotRundownItem { Slug = "Extra" }));
        _shallot.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = @"C:\takes\gone.mp4"; });

        Assert.True((await _history.UndoAsync()).Done);
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Slug == "Extra");
        Assert.True((await _history.RedoAsync()).Done);
        Assert.Contains(_shallot.Current.Rundown, x => x.Slug == "Extra");
    }

    [Fact]
    public void A_take_that_finishes_with_no_page_open_is_attached_to_its_story_even_after_another_recording()
    {
        var item = Seed("Lead story");
        var take = Path.Combine(_root, "take.mp4");
        File.WriteAllText(take, "made-up video");
        var saved = new List<ShallotTakeSavedEventArgs>();
        _shallot.TakeSaved += (_, e) => saved.Add(e);
        _shallot.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = take; });
        _recorder.Set(new OfflineRecordingStatus(StreamRecordingPhase.Recording, take));
        Assert.Equal(item.Id, _shallot.Current.RecordingRundownId);

        // She left the page and later recorded something else; the recorder no longer remembers this take.
        _recorder.Set(new OfflineRecordingStatus(StreamRecordingPhase.Idle, Path.Combine(_root, "other.mp4"), Elapsed: TimeSpan.FromSeconds(3)));

        var story = _shallot.Current.Rundown.Single(x => x.Id == item.Id);
        Assert.Equal(take, story.RecordingPath);
        Assert.Null(_shallot.Current.RecordingRundownId);
        Assert.Null(_shallot.Current.RecordingFilePath);
        var one = Assert.Single(saved);
        Assert.Equal("Lead story", one.Slug);
    }

    [Fact]
    public async Task A_leftover_link_is_attached_on_load_when_its_file_exists_and_cleared_when_it_does_not()
    {
        var item = Seed("Lead story");
        var take = Path.Combine(_root, "kept.mp4");
        File.WriteAllText(take, "made-up video");
        _shallot.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = take; });
        await _shallot.FlushAsync();

        using (var again = new ShallotService(_paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance, null, new FakeRecorder()))
        {
            Assert.Equal(take, again.Current.Rundown.Single(x => x.Id == item.Id).RecordingPath);
            Assert.Null(again.Current.RecordingRundownId);
            again.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = Path.Combine(_root, "missing.mp4"); });
            await again.FlushAsync();
        }

        using var last = new ShallotService(_paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance, null, new FakeRecorder());
        Assert.Null(last.Current.RecordingRundownId);
        Assert.Null(last.Current.RecordingFilePath);
        Assert.Equal(take, last.Current.Rundown.Single(x => x.Id == item.Id).RecordingPath);
    }

    private sealed class FakeRecorder : IOfflineRecording
    {
        public OfflineRecordingStatus Status { get; private set; } = new();
        public event EventHandler? Changed;

        public void Set(OfflineRecordingStatus status)
        {
            Status = status;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ToggleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TimeSpan?> MarkAsync(CancellationToken cancellationToken = default) => Task.FromResult<TimeSpan?>(null);
    }

    [Fact]
    public void The_history_words_never_hold_the_script_or_the_take_path()
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Single(x => x.Id == item.Id).Script = "PRIVATE SCRIPT 2");
        _shallot.Edit(state =>
        {
            var script = state.Scripts[0];
            script.Sections[0].Text = "PRIVATE SCRIPT LIBRARY";
        });
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, item.Id, 1));
        var text = string.Join(" ", _history.UndoItems.Select(x => x.Description + " " + x.Area));
        Assert.DoesNotContain("PRIVATE SCRIPT", text);
        Assert.DoesNotContain("lead.mp4", text);
        Assert.DoesNotContain("takes", text);
    }
}
