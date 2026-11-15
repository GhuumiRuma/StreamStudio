using System.Text.Json;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// Bringing sounds that already exist (the soundboard's, for one) into My recordings: copied in once, safe to repeat, and
/// the files they came from are only ever read.
/// </summary>
public sealed class RecordingLibraryImportTests : IDisposable
{
    private readonly LibraryRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private ImportCandidate Candidate(string fileName, byte[] bytes, string name) =>
        new(_rig.Source(fileName, bytes), name);

    private string[] MasterFiles() =>
        [.. Directory.GetFiles(_rig.Folder).Where(file => RecordingFiles.IsValidId(Path.GetFileNameWithoutExtension(file)))];

    [Fact]
    public async Task Sounds_are_copied_in_with_the_names_they_are_given_and_marked_as_from_the_soundboard()
    {
        var wav = TestSounds.Wav(0.5);
        var mp3 = TestSounds.Mp3("one");
        var ogg = TestSounds.Ogg("one");
        var candidates = new[]
        {
            Candidate("a.wav", wav, "Airhorn"),
            Candidate("b.mp3", mp3, "Applause"),
            Candidate("c.ogg", ogg, "Boo"),
        };
        var bytesBefore = candidates.Select(c => File.ReadAllBytes(c.Path)).ToArray();
        var timesBefore = candidates.Select(c => File.GetLastWriteTimeUtc(c.Path)).ToArray();
        var changes = LibraryRig.Watch(_rig.Library);

        var outcome = await _rig.Library.ImportFilesAsync(candidates);

        Assert.Equal(new ImportOutcome(3, 3, 0, 0), outcome);
        Assert.Equal(new[] { "Airhorn", "Applause", "Boo" }, LibraryRig.Names(_rig.Library));
        var list = _rig.Library.List();
        Assert.All(list, recording => Assert.Equal(RecordingSource.Soundboard, recording.Source));
        Assert.Equal(new[] { "wav", "mp3", "ogg" }, list.Select(r => r.Format).ToArray());
        Assert.Equal(new int?[] { 500, null, null }, list.Select(r => r.DurationMs).ToArray());
        Assert.Equal(new[] { wav, mp3, ogg }, list.Select(r => File.ReadAllBytes(_rig.Master(r))).ToArray());
        Assert.Equal(new long[] { wav.Length, mp3.Length, ogg.Length }, list.Select(r => r.Bytes).ToArray());
        Assert.Equal(1, changes.Count);
        for (var i = 0; i < candidates.Length; i++)
        {
            Assert.Equal(bytesBefore[i], File.ReadAllBytes(candidates[i].Path));
            Assert.Equal(timesBefore[i], File.GetLastWriteTimeUtc(candidates[i].Path));
        }

        Assert.Equal(3, MasterFiles().Length);
        Assert.Equal(LibraryRig.Names(_rig.Library), LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task A_sound_at_any_rate_still_gets_its_length()
    {
        var candidate = Candidate("other.wav", TestSounds.OtherWav(44100, 1, 44100), "One second");

        var outcome = await _rig.Library.ImportFilesAsync([candidate]);

        Assert.Equal(1, outcome.Added);
        Assert.Equal(1000, Assert.Single(_rig.Library.List()).DurationMs);
    }

    [Fact]
    public async Task Imported_sounds_come_in_front_of_older_ones_in_the_order_they_were_given()
    {
        await _rig.KeepAsync("Older");
        _rig.Time.Advance(TimeSpan.FromMinutes(1));

        await _rig.Library.ImportFilesAsync(
        [
            Candidate("x.mp3", TestSounds.Mp3("x"), "First given"),
            Candidate("y.mp3", TestSounds.Mp3("y"), "Second given"),
        ]);

        Assert.Equal(new[] { "First given", "Second given", "Older" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(LibraryRig.Names(_rig.Library), LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task Names_are_made_safe_when_sounds_are_brought_in()
    {
        await _rig.Library.ImportFilesAsync(
        [
            Candidate("a.mp3", TestSounds.Mp3("a"), "CON"),
            Candidate("b.mp3", TestSounds.Mp3("b"), "   "),
            Candidate("c.mp3", TestSounds.Mp3("c"), new string('z', 100)),
        ]);

        Assert.Equal(new[] { "My CON", "My recording", new string('z', RecordingNames.MaxLength) }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task Bringing_the_same_sounds_in_again_adds_nothing()
    {
        var candidates = new[]
        {
            Candidate("a.wav", TestSounds.Wav(0.5), "Airhorn"),
            Candidate("b.mp3", TestSounds.Mp3("one"), "Applause"),
            Candidate("c.ogg", TestSounds.Ogg("one"), "Boo"),
        };
        await _rig.Library.ImportFilesAsync(candidates);
        var files = Directory.GetFiles(_rig.Folder).Order().ToArray();
        var changes = LibraryRig.Watch(_rig.Library);
        var names = LibraryRig.Names(_rig.Library);

        var again = await _rig.Library.ImportFilesAsync(candidates);

        Assert.Equal(new ImportOutcome(3, 0, 3, 0), again);
        Assert.Equal(0, changes.Count);
        Assert.Equal(names, LibraryRig.Names(_rig.Library));
        Assert.Equal(files, Directory.GetFiles(_rig.Folder).Order().ToArray());
    }

    [Fact]
    public async Task Sounds_are_still_recognised_after_the_app_is_opened_again()
    {
        var candidates = new[]
        {
            Candidate("a.wav", TestSounds.Wav(0.5), "Airhorn"),
            Candidate("b.mp3", TestSounds.Mp3("one"), "Applause"),
        };
        await _rig.Library.ImportFilesAsync(candidates);
        var again = await _rig.RestartAsync();

        var outcome = await again.ImportFilesAsync(candidates);

        Assert.Equal(new ImportOutcome(2, 0, 2, 0), outcome);
        Assert.Equal(2, again.Count);
    }

    [Fact]
    public async Task The_same_sound_twice_in_one_go_is_brought_in_once()
    {
        var bytes = TestSounds.Mp3("same");

        var outcome = await _rig.Library.ImportFilesAsync(
        [
            Candidate("first.mp3", bytes, "First"),
            Candidate("second.mp3", bytes, "Second"),
        ]);

        Assert.Equal(new ImportOutcome(2, 1, 1, 0), outcome);
        Assert.Equal(new[] { "First" }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task A_sound_that_was_recorded_is_not_brought_in_again_under_another_name()
    {
        await _rig.KeepAsync("Recorded");

        var outcome = await _rig.Library.ImportFilesAsync([Candidate("copy.wav", TestSounds.Wav(0.5, 440), "Same sound")]);

        Assert.Equal(new ImportOutcome(1, 0, 1, 0), outcome);
        Assert.Equal(new[] { "Recorded" }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task A_sound_whose_list_entry_has_no_fingerprint_is_still_recognised()
    {
        var id = LibraryRig.NewId();
        var bytes = TestSounds.Wav(0.5, 523);
        _rig.Place(id + ".wav", bytes);
        File.WriteAllText(_rig.Index, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            recordings = new[] { new { id, name = "From long ago", savedAt = "2025-02-01T10:00:00.0000000+00:00", format = "wav", source = "recorded" } },
        }));
        var library = await _rig.RestartAsync();

        var outcome = await library.ImportFilesAsync([Candidate("same.wav", bytes, "Same")]);

        Assert.Equal(new ImportOutcome(1, 0, 1, 0), outcome);
        Assert.Equal(new[] { "From long ago" }, LibraryRig.Names(library));
    }

    [Fact]
    public async Task Imported_sounds_can_be_used_and_read_like_any_other()
    {
        var mp3 = TestSounds.Mp3("song");
        await _rig.Library.ImportFilesAsync([Candidate("song.mp3", mp3, "My song")]);
        var imported = Assert.Single(_rig.Library.List());

        var use = await _rig.Library.OpenForUseAsync(imported.Id);
        var audio = await _rig.Library.ReadAudioAsync(imported.Id);

        Assert.Null(use.Problem);
        Assert.Equal("My song.mp3", Path.GetFileName(use.Sound!.FilePath));
        Assert.Equal(mp3, File.ReadAllBytes(use.Sound.FilePath));
        Assert.Equal("mp3", audio.Format);
        Assert.Equal(mp3, audio.Data);
        Assert.Null(audio.DurationMs);
        use.Sound.Discard();
    }

    [Fact]
    public async Task Things_that_cannot_be_brought_in_are_skipped_and_counted_and_nothing_is_left_behind()
    {
        var locked = _rig.Source("locked.mp3", TestSounds.Mp3("locked"));
        var tooBig = _rig.Source("big.wav", TestSounds.Wav(0.5, 300));
        using (var big = new FileStream(tooBig, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            big.SetLength(IMediaLibrary.MaxAudioBytes + 1);
        }

        var candidates = new[]
        {
            Candidate("picture.mp3", TestSounds.Png(), "A picture"),
            Candidate("words.mp3", TestSounds.Words(), "Words"),
            Candidate("empty.mp3", [], "Empty"),
            new ImportCandidate(Path.Combine(_rig.Sources, "missing.mp3"), "Missing"),
            new ImportCandidate("", "No path"),
            new ImportCandidate("bad\0name.wav", "Odd path"),
            null!,
            new ImportCandidate(_rig.Sources, "A folder"),
            new ImportCandidate(locked, "Locked"),
            new ImportCandidate(tooBig, "Too big"),
            Candidate("good.mp3", TestSounds.Mp3("good"), "Good"),
        };

        ImportOutcome outcome;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = await _rig.Library.ImportFilesAsync(candidates);
        }

        Assert.Equal(new ImportOutcome(11, 1, 0, 10), outcome);
        Assert.Equal(new[] { "Good" }, LibraryRig.Names(_rig.Library));
        Assert.Single(MasterFiles());
        Assert.DoesNotContain(Directory.GetFiles(_rig.Folder, "*.tmp"), file => RecordingFiles.IsValidId(Path.GetFileNameWithoutExtension(file)));
    }

    [Fact]
    public async Task An_import_stops_at_the_limit_and_says_so()
    {
        var small = _rig.Restart(maxRecordings: 2);

        var outcome = await small.ImportFilesAsync(
        [
            Candidate("a.mp3", TestSounds.Mp3("a"), "A"),
            Candidate("b.mp3", TestSounds.Mp3("b"), "B"),
            Candidate("c.mp3", TestSounds.Mp3("c"), "C"),
        ]);

        Assert.Equal(new ImportOutcome(3, 2, 0, 1, RecordingProblem.LibraryFull), outcome);
        Assert.Equal(new[] { "A", "B" }, LibraryRig.Names(small));
        Assert.Equal(2, MasterFiles().Length);
    }

    [Fact]
    public async Task A_locked_list_stops_an_import_before_it_copies_anything()
    {
        await _rig.KeepAsync("Earlier");
        var before = Directory.GetFiles(_rig.Folder).Order().ToArray();
        var again = _rig.Restart();
        var candidates = new[]
        {
            Candidate("a.mp3", TestSounds.Mp3("a"), "A"),
            Candidate("b.mp3", TestSounds.Mp3("b"), "B"),
        };

        ImportOutcome outcome;
        using (new FileStream(_rig.Index, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            outcome = await again.ImportFilesAsync(candidates);
        }

        Assert.Equal(new ImportOutcome(2, 0, 0, 2, RecordingProblem.CouldNotAccess), outcome);
        Assert.Equal(before, Directory.GetFiles(_rig.Folder).Order().ToArray());
    }

    [Fact]
    public async Task Nothing_to_bring_in_is_fine()
    {
        var changes = LibraryRig.Watch(_rig.Library);

        var none = await _rig.Library.ImportFilesAsync([]);
        var missing = await _rig.Library.ImportFilesAsync(null!);

        Assert.Equal(new ImportOutcome(0, 0, 0, 0), none);
        Assert.Equal(new ImportOutcome(0, 0, 0, 0), missing);
        Assert.Equal(0, changes.Count);
    }

    [Fact]
    public async Task An_import_that_cannot_be_saved_is_taken_back_completely()
    {
        await _rig.Library.PrepareAsync();
        Directory.CreateDirectory(_rig.Index);
        var changes = LibraryRig.Watch(_rig.Library);

        var outcome = await _rig.Library.ImportFilesAsync(
        [
            Candidate("a.mp3", TestSounds.Mp3("a"), "A"),
            Candidate("b.wav", TestSounds.Wav(0.5), "B"),
        ]);

        Assert.Equal(new ImportOutcome(2, 0, 0, 2, RecordingProblem.CouldNotAccess), outcome);
        Assert.Equal(0, _rig.Library.Count);
        Assert.Empty(MasterFiles());
        Assert.Equal(0, changes.Count);
    }

    [Fact]
    public async Task Two_imports_at_once_take_turns_and_nothing_is_added_twice()
    {
        var candidates = new[]
        {
            Candidate("a.wav", TestSounds.Wav(0.5), "Airhorn"),
            Candidate("b.mp3", TestSounds.Mp3("one"), "Applause"),
            Candidate("c.ogg", TestSounds.Ogg("one"), "Boo"),
        };

        var outcomes = await Task.WhenAll(
            _rig.Library.ImportFilesAsync(candidates),
            _rig.Library.ImportFilesAsync(candidates));

        Assert.Equal(3, outcomes.Sum(o => o.Added));
        Assert.Equal(3, outcomes.Sum(o => o.AlreadyThere));
        Assert.Equal(3, _rig.Library.Count);
        Assert.Equal(3, MasterFiles().Length);
    }

    [Fact]
    public async Task Importing_while_keeping_and_deleting_leaves_a_list_that_adds_up()
    {
        var doomed = await _rig.KeepAsync("Doomed");
        var candidates = Enumerable.Range(0, 8)
            .Select(i => Candidate($"s{i}.mp3", TestSounds.Mp3("s" + i), $"Imported {i}"))
            .ToArray();
        var fresh = _rig.Source("fresh.wav", TestSounds.Wav(0.5, 777));

        await Task.WhenAll(
            _rig.Library.ImportFilesAsync(candidates),
            _rig.Library.AddAsync(fresh, "Fresh"),
            _rig.Library.DeleteAsync(doomed.Id));

        Assert.Equal(9, _rig.Library.Count);
        Assert.Equal(9, MasterFiles().Length);
        Assert.All(_rig.Library.List(), recording => Assert.True(File.Exists(_rig.Master(recording))));
        Assert.Equal(LibraryRig.Names(_rig.Library), LibraryRig.Names(await _rig.RestartAsync()));
    }
}
