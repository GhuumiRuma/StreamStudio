using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.History;

/// <summary>Removing a story from the ShallotStudio rundown is one undoable change; the private script never reaches the history words.</summary>
public sealed class ShallotHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-shallot-history-" + Guid.NewGuid().ToString("N"));
    private readonly UndoHistory _history;
    private readonly ShallotService _shallot;
    private readonly ShallotChanges _changes;

    public ShallotHistoryTests()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        _history = new UndoHistory(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);
        _shallot = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        _changes = new ShallotChanges(_history, _shallot);
    }

    public void Dispose()
    {
        _shallot.Dispose();
        _history.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    private ShallotRundownItem Remove(string slug)
    {
        _shallot.Update(state =>
        {
            state.Rundown.Add(new ShallotRundownItem { Slug = "First", Script = "first words" });
            state.Rundown.Add(new ShallotRundownItem { Slug = slug, Script = "PRIVATE SCRIPT", RecordingPath = @"C:\takes\lead.mp4" });
            state.Rundown.Add(new ShallotRundownItem { Slug = "Last" });
        });
        var item = _shallot.Current.Rundown.Single(x => x.Slug == slug);
        var index = _shallot.Current.Rundown.IndexOf(item);
        _shallot.Update(state => ShallotChanges.RemoveFrom(state, item.Id, index));
        _changes.RecordRundownItemRemoved(item, index);
        return item;
    }

    [Fact]
    public async Task Undo_puts_the_story_back_where_it_was_with_its_script_and_Redo_removes_it_again()
    {
        var item = Remove("Lead story");
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Id == item.Id);
        Assert.Equal("Removed “Lead story” from the rundown", _history.NextUndo!.Description);

        Assert.True((await _history.UndoAsync()).Done);
        var back = _shallot.Current.Rundown.Single(x => x.Id == item.Id);
        Assert.Equal("PRIVATE SCRIPT", back.Script);
        Assert.Equal(@"C:\takes\lead.mp4", back.RecordingPath);
        Assert.Equal(item.Id, _shallot.Current.SelectedRundownId);
        Assert.Equal("Lead story", _shallot.Current.Rundown[_shallot.Current.Rundown.ToList().FindIndex(x => x.Id == item.Id)].Slug);

        Assert.True((await _history.RedoAsync()).Done);
        Assert.DoesNotContain(_shallot.Current.Rundown, x => x.Id == item.Id);
    }

    [Fact]
    public void The_history_words_never_hold_the_script_or_the_take_path()
    {
        Remove("Lead story");
        Assert.Single(_history.UndoItems);
        var text = string.Join(" ", _history.UndoItems.Select(x => x.Description + " " + x.Area));
        Assert.DoesNotContain("PRIVATE SCRIPT", text);
        Assert.DoesNotContain("lead.mp4", text);
    }
}
