using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.History;

/// <summary>Renaming, deleting and bringing in sounds in My recordings, each undone and redone, on real files.</summary>
public sealed class RecordingHistoryTests : IDisposable
{
    private readonly LibraryRig _rig = new();
    private readonly UndoHistory _history;
    private readonly RecordingLibraryChanges _changes;

    public RecordingHistoryTests()
    {
        _history = new UndoHistory(new FakeTimeProvider(LibraryRig.Start), NullLogger<UndoHistory>.Instance, null);
        _changes = new RecordingLibraryChanges(_rig.Library, _history);
    }

    public void Dispose()
    {
        _history.Dispose();
        _rig.Dispose();
    }

    private string TrashFile(SavedRecording r) => Path.Combine(_rig.Folder, "trash", r.Id + "." + r.Format);

    private static void Done(HistoryResult r) => Assert.True(r.Done, r.ToString());

    [Fact]
    public async Task Renaming_a_sound_undoes_to_the_old_name_and_redoes_to_the_new_one()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");

        Assert.True((await _changes.RenameAsync(kept.Id, "Raid horn")).Ok);
        Assert.Equal(["Raid horn"], LibraryRig.Names(_rig.Library));

        Done(await _history.UndoAsync(ct));
        Assert.Equal(["Boss pull"], LibraryRig.Names(_rig.Library));
        Done(await _history.RedoAsync(ct));
        Assert.Equal(["Raid horn"], LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task Renaming_to_the_same_name_records_nothing()
    {
        var kept = await _rig.KeepAsync("Boss pull");

        await _changes.RenameAsync(kept.Id, "Boss pull");

        Assert.Empty(_history.UndoItems);
    }

    [Fact]
    public async Task A_deleted_sound_goes_to_the_trash_and_undo_puts_the_same_file_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        var bytes = File.ReadAllBytes(_rig.Master(kept));

        Assert.True((await _changes.DeleteAsync(kept.Id)).Ok);
        Assert.Empty(_rig.Library.List());
        Assert.False(File.Exists(_rig.Master(kept)));
        Assert.True(File.Exists(TrashFile(kept)));

        Done(await _history.UndoAsync(ct));
        Assert.Equal(kept, Assert.Single(_rig.Library.List()));
        Assert.Equal(bytes, File.ReadAllBytes(_rig.Master(kept)));
        Assert.False(File.Exists(TrashFile(kept)));

        Done(await _history.RedoAsync(ct));
        Assert.Empty(_rig.Library.List());
        Assert.True(File.Exists(TrashFile(kept)));
    }

    [Fact]
    public async Task Deleting_again_after_an_undo_keeps_the_file_so_the_second_undo_works()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        var bytes = File.ReadAllBytes(_rig.Master(kept));
        await _changes.DeleteAsync(kept.Id);
        Done(await _history.UndoAsync(ct));
        await _changes.DeleteAsync(kept.Id);
        await Task.Delay(300, ct);

        Assert.True(File.Exists(TrashFile(kept)));
        Done(await _history.UndoAsync(ct));
        Assert.Equal(bytes, File.ReadAllBytes(_rig.Master(kept)));
    }

    [Fact]
    public async Task An_import_entry_falling_off_the_history_does_not_take_the_file_of_a_later_delete()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        _changes.RecordImport(new ImportOutcome(1, 1, 0, 0) { AddedRecordings = [kept] });
        var import = _history.FindUndo(_ => true);
        await _changes.DeleteAsync(kept.Id);

        // Only the import entry leaves; the delete entry still needs the file.
        _history.RemoveWhere(e => ReferenceEquals(e, import));
        await Task.Delay(300, ct);

        Assert.True(File.Exists(TrashFile(kept)));
    }

    [Fact]
    public async Task A_sound_whose_file_is_missing_can_still_be_deleted()
    {
        var kept = await _rig.KeepAsync("Boss pull");
        File.Delete(_rig.Master(kept));

        Assert.True((await _changes.DeleteAsync(kept.Id)).Ok);

        Assert.Empty(_rig.Library.List());
        Assert.Empty(_history.UndoItems);
    }

    [Fact]
    public async Task An_undo_of_an_import_retried_after_it_trashed_a_copy_counts_that_copy_as_done()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        _changes.RecordImport(new ImportOutcome(1, 1, 0, 0) { AddedRecordings = [kept] });
        await _rig.Library.TrashAsync(kept.Id);

        Done(await _history.UndoAsync(ct));
        Assert.True(File.Exists(TrashFile(kept)));
    }

    [Fact]
    public async Task An_undone_delete_keeps_its_place_in_the_list()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await _rig.KeepAsync("First");
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        await _rig.KeepAsync("Second", hz: 500);
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        await _rig.KeepAsync("Third", hz: 600);

        await _changes.DeleteAsync(first.Id);
        Done(await _history.UndoAsync(ct));

        Assert.Equal(["Third", "Second", "First"], LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task A_deleted_sound_is_removed_for_good_once_its_entry_has_left_the_history()
    {
        var kept = await _rig.KeepAsync("Boss pull");
        await _changes.DeleteAsync(kept.Id);
        Assert.True(File.Exists(TrashFile(kept)));

        _history.Clear();
        await WaitUntilAsync(() => !File.Exists(TrashFile(kept)));

        Assert.False(File.Exists(TrashFile(kept)));
        Assert.Empty(_rig.Library.List());
    }

    [Fact]
    public async Task Discarding_does_nothing_for_a_sound_that_was_put_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        await _changes.DeleteAsync(kept.Id);
        Done(await _history.UndoAsync(ct));

        await _rig.Library.DiscardTrashedAsync(kept.Id);

        Assert.True(File.Exists(_rig.Master(kept)));
        Assert.Single(_rig.Library.List());
    }

    [Fact]
    public async Task The_trash_is_emptied_at_the_next_start()
    {
        var kept = await _rig.KeepAsync("Boss pull");
        await _changes.DeleteAsync(kept.Id);

        var restarted = await _rig.RestartAsync();

        Assert.False(File.Exists(TrashFile(kept)));
        Assert.Empty(restarted.List());
    }

    [Fact]
    public async Task Undo_of_a_delete_greys_with_a_plain_reason_when_the_file_is_gone()
    {
        var ct = TestContext.Current.CancellationToken;
        var kept = await _rig.KeepAsync("Boss pull");
        await _changes.DeleteAsync(kept.Id);
        File.Delete(TrashFile(kept));

        var result = await _history.UndoAsync(ct);

        Assert.False(result.Done);
        Assert.Empty(_rig.Library.List());
    }

    [Fact]
    public async Task Bringing_sounds_in_undoes_by_removing_them_and_redoes_by_bringing_them_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = _rig.Source("a.wav", TestSounds.Wav(0.5, 440));
        var b = _rig.Source("b.wav", TestSounds.Wav(0.5, 550));

        var outcome = await _rig.Library.ImportFilesAsync([new ImportCandidate(a, "A"), new ImportCandidate(b, "B")]);
        _changes.RecordImport(outcome);
        Assert.Equal(2, outcome.AddedRecordings.Count);
        Assert.Equal(2, _rig.Library.Count);

        Done(await _history.UndoAsync(ct));
        Assert.Equal(0, _rig.Library.Count);
        Done(await _history.RedoAsync(ct));
        Assert.Equal(2, _rig.Library.Count);
    }

    [Fact]
    public async Task An_import_that_added_nothing_records_nothing()
    {
        var a = _rig.Source("a.wav", TestSounds.Wav(0.5, 440));
        await _rig.Library.ImportFilesAsync([new ImportCandidate(a, "A")]);

        var again = await _rig.Library.ImportFilesAsync([new ImportCandidate(a, "A")]);
        _changes.RecordImport(again);

        Assert.Empty(_history.UndoItems);
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
    }
}
