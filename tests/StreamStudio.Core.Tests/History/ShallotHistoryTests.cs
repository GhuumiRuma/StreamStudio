using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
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

    public ShallotHistoryTests()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        _history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, null);
        _shallot = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance, _history);
        _shallot.Update(state => state.Rundown.Clear());
    }

    [Fact]
    public void CopyInto_copies_every_public_settable_property_so_a_new_one_cannot_be_dropped_on_undo()
    {
        var copyInto = typeof(ShallotService).GetMethod("CopyInto", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var properties = typeof(ShallotState).GetProperties().Where(p => p.CanRead && p.SetMethod is { IsPublic: true }).ToList();
        Assert.NotEmpty(properties);

        foreach (var property in properties)
        {
            var source = new ShallotState();
            var target = new ShallotState();
            var other = Different(property.PropertyType, property.GetValue(source));
            property.SetValue(source, other);

            copyInto.Invoke(null, [target, source]);

            Assert.True(Equals(other, property.GetValue(target)), $"CopyInto leaves out {property.Name}, so Undo would lose it.");
        }
    }

    private static object? Different(Type type, object? current)
    {
        if (type == typeof(string)) return "different";
        if (type == typeof(bool)) return !(bool)current!;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().First(v => !Equals(v, current));
        if (type == typeof(int)) return (int)current! + 7;
        if (type == typeof(long)) return (long)current! + 7;
        if (type == typeof(double)) return (double)current! + 7;
        if (Nullable.GetUnderlyingType(type) is { } inner) return Different(inner, Activator.CreateInstance(inner));
        return Activator.CreateInstance(type);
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
    public void Live_controls_and_bookkeeping_record_nothing()
    {
        var item = Seed("Lead story");
        _shallot.Update(state => { state.OnAirRundownId = item.Id; state.SelectedRundownId = item.Id; });
        _shallot.Update(state => state.Graphics.TickerTextId = "abc");
        _shallot.Update(state => state.Rundown[1].RecordingPath = @"C:\takes\other.mp4");
        _shallot.Edit(state => state.RecordingRundownId = item.Id);
        Assert.Empty(_history.UndoItems);
    }

    [Fact]
    public async Task Undoing_an_add_or_remove_while_recording_is_blocked()
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Add(new ShallotRundownItem { Slug = "Extra" }));
        _shallot.Update(state => { state.RecordingRundownId = item.Id; state.RecordingFilePath = @"C:\takes\now.mp4"; state.SelectedRundownId = item.Id; });
        var result = await _history.UndoAsync();
        Assert.False(result.Done);
        Assert.Contains(_shallot.Current.Rundown, x => x.Slug == "Extra");
    }

    [Fact]
    public void The_history_words_never_hold_the_script_or_the_take_path()
    {
        var item = Seed("Lead story");
        _shallot.Edit(state => state.Rundown.Single(x => x.Id == item.Id).Script = "PRIVATE SCRIPT 2");
        _shallot.Edit(state => ShallotRundownEdits.RemoveFrom(state, item.Id, 1));
        var text = string.Join(" ", _history.UndoItems.Select(x => x.Description + " " + x.Area));
        Assert.DoesNotContain("PRIVATE SCRIPT", text);
        Assert.DoesNotContain("lead.mp4", text);
        Assert.DoesNotContain("takes", text);
    }
}
