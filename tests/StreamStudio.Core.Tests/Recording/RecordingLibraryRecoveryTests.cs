using System.Text.Json;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// When the list of recordings on the drive is missing, damaged, half-written, locked or full of things nobody should
/// trust, no sound file is lost, nothing outside the folder is touched, and nothing is thrown at the page.
/// </summary>
public sealed class RecordingLibraryRecoveryTests : IDisposable
{
    private const string SavedAt = "2025-02-01T10:00:00.0000000+00:00";
    private const string Recovered = "Recovered sound";

    private readonly LibraryRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static string IndexJson(params object?[] recordings) =>
        JsonSerializer.Serialize(new { schemaVersion = 1, recordings });

    private static object Entry(string? id, string? name, string format = "wav", string source = "recorded") =>
        new { id, name, savedAt = SavedAt, format, source };

    [Fact]
    public async Task With_no_list_the_sounds_in_the_folder_are_found_again()
    {
        var idOne = LibraryRig.NewId();
        var idTwo = LibraryRig.NewId();
        var one = _rig.Place(idOne + ".wav", TestSounds.Wav(0.5, 440));
        var two = _rig.Place(idTwo + ".wav", TestSounds.Wav(0.5, 500));

        var library = await _rig.RestartAsync();

        Assert.True(library.IsLoaded);
        Assert.Equal(new[] { Recovered, Recovered }, LibraryRig.Names(library));
        Assert.Equal(new[] { idOne, idTwo }.Order().ToArray(), library.List().Select(r => r.Id).Order().ToArray());
        Assert.All(library.List(), recording =>
        {
            Assert.Equal("wav", recording.Format);
            Assert.Equal(RecordingSource.Recorded, recording.Source);
            Assert.Equal(500, recording.DurationMs);
        });
        Assert.True(File.Exists(one));
        Assert.True(File.Exists(two));
        var index = File.ReadAllText(_rig.Index);
        Assert.Contains(idOne, index, StringComparison.Ordinal);
        Assert.Contains(idTwo, index, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("\"words\"")]
    [InlineData("{\"schemaVersion\":\"one\"}")]
    [InlineData("{\"recordings\":\"nope\"}")]
    [InlineData("{\"recordings\":[1,2,3]}")]
    [InlineData("{\"schemaVersion\":1,\"recordings\":[{\"id\":")]
    public async Task A_damaged_list_is_kept_aside_and_the_sounds_are_found_again(string damaged)
    {
        var idOne = LibraryRig.NewId();
        var idTwo = LibraryRig.NewId();
        var one = _rig.Place(idOne + ".wav", TestSounds.Wav(0.5, 440));
        var two = _rig.Place(idTwo + ".wav", TestSounds.Wav(0.5, 500));
        File.WriteAllText(_rig.Index, damaged);

        var library = await _rig.RestartAsync();

        Assert.True(library.IsLoaded);
        Assert.Equal(new[] { Recovered, Recovered }, LibraryRig.Names(library));
        var kept = Assert.Single(Directory.GetFiles(_rig.Folder, "library.json.corrupt-*"));
        Assert.Equal(damaged, File.ReadAllText(kept));
        Assert.True(File.Exists(one));
        Assert.True(File.Exists(two));
        var index = File.ReadAllText(_rig.Index);
        Assert.Contains(idOne, index, StringComparison.Ordinal);
        Assert.Contains(idTwo, index, StringComparison.Ordinal);
        var again = await _rig.RestartAsync();
        Assert.Equal(library.List().ToArray(), again.List().ToArray());
    }

    [Fact]
    public async Task A_damaged_list_is_replaced_by_the_last_good_copy_and_nothing_is_lost()
    {
        var alpha = await _rig.KeepAsync("Alpha");
        var beta = await _rig.KeepAsync("Beta", hz: 500);
        File.WriteAllText(_rig.Index, "{ damaged");

        var library = await _rig.RestartAsync();

        Assert.Equal(2, library.Count);
        Assert.Equal(new[] { "Alpha", Recovered }.Order().ToArray(), LibraryRig.Names(library).Order().ToArray());
        Assert.Single(Directory.GetFiles(_rig.Folder, "library.json.corrupt-*"));
        Assert.True(File.Exists(_rig.Master(alpha)));
        Assert.True(File.Exists(_rig.Master(beta)));
    }

    [Fact]
    public async Task A_list_from_a_newer_version_is_read_and_a_copy_of_it_is_kept()
    {
        var id = LibraryRig.NewId();
        var master = _rig.Place(id + ".wav", TestSounds.Wav());
        var original = JsonSerializer.Serialize(new
        {
            schemaVersion = 99,
            somethingNew = new { colour = "blue" },
            recordings = new[] { new { id, name = "From the future", savedAt = SavedAt, format = "wav", source = "recorded", moreNew = true } },
        });
        File.WriteAllText(_rig.Index, original);

        var library = await _rig.RestartAsync();

        Assert.Equal(new[] { "From the future" }, LibraryRig.Names(library));
        var kept = Assert.Single(Directory.GetFiles(_rig.Folder, "library.json.keep-*"));
        Assert.Equal(original, File.ReadAllText(kept));
        Assert.Empty(Directory.GetFiles(_rig.Folder, "library.json.corrupt-*"));
        Assert.True(File.Exists(master));
    }

    [Fact]
    public async Task A_half_written_copy_left_by_a_crash_does_no_harm()
    {
        await _rig.KeepAsync("Kept");
        File.WriteAllText(_rig.Index + ".tmp", "{ half written");

        var library = await _rig.RestartAsync();

        Assert.Equal(new[] { "Kept" }, LibraryRig.Names(library));
        Assert.Empty(Directory.GetFiles(_rig.Folder, "library.json.corrupt-*"));
    }

    [Fact]
    public async Task Nothing_in_a_list_is_trusted_and_nothing_outside_the_folder_is_touched()
    {
        var good = await _rig.KeepAsync("Good");
        var outside = _rig.Source("outside.wav", TestSounds.Wav(0.5, 700));
        var outsideBytes = File.ReadAllBytes(outside);
        var exeId = LibraryRig.NewId();
        var exe = _rig.Place(exeId + ".exe", TestSounds.Wav());
        File.WriteAllText(_rig.Index, IndexJson(
            null,
            Entry(good.Id, "Good"),
            Entry(good.Id, "Imposter"),
            Entry(@"..\..\outside", "Hostile one"),
            Entry("../outside", "Hostile two"),
            Entry(outside, "Hostile three"),
            Entry(LibraryRig.UpperId, "Hostile four"),
            Entry(LibraryRig.SomeId, "Nothing there"),
            Entry(exeId, "Not a sound", format: "exe"),
            Entry(null, "No id"),
            Entry(good.Id + "\n", "Hostile five")));

        var library = await _rig.RestartAsync();

        Assert.Equal(new[] { "Good" }, LibraryRig.Names(library));
        Assert.Equal(outsideBytes, File.ReadAllBytes(outside));
        Assert.True(File.Exists(_rig.Master(good)));
        Assert.True(File.Exists(exe));
        var index = File.ReadAllText(_rig.Index);
        Assert.DoesNotContain("Imposter", index, StringComparison.Ordinal);
        Assert.DoesNotContain("Hostile", index, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing there", index, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_in_a_list_is_made_safe_and_a_missing_date_is_filled_in()
    {
        var id = LibraryRig.NewId();
        var master = _rig.Place(id + ".wav", TestSounds.Wav());
        File.WriteAllText(_rig.Index, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            recordings = new[] { new { id, name = "CON", savedAt = "not a date", format = (string?)null, source = (string?)null } },
        }));

        var library = await _rig.RestartAsync();

        var recording = Assert.Single(library.List());
        Assert.Equal("My CON", recording.Name);
        Assert.Equal("wav", recording.Format);
        Assert.Equal(RecordingSource.Recorded, recording.Source);
        Assert.Equal(new DateTimeOffset(File.GetLastWriteTimeUtc(master), TimeSpan.Zero), recording.SavedAt);
    }

    [Fact]
    public async Task A_sound_whose_file_is_missing_or_empty_is_dropped_from_the_list_and_nothing_is_deleted()
    {
        var kept = await _rig.KeepAsync("Kept");
        var gone = await _rig.KeepAsync("Gone", hz: 500);
        var emptied = await _rig.KeepAsync("Emptied", hz: 600);
        File.Delete(_rig.Master(gone));
        File.WriteAllBytes(_rig.Master(emptied), []);

        var library = await _rig.RestartAsync();

        Assert.Equal(new[] { "Kept" }, LibraryRig.Names(library));
        Assert.True(File.Exists(_rig.Master(kept)));
        Assert.True(File.Exists(_rig.Master(emptied)));
        var index = File.ReadAllText(_rig.Index);
        Assert.DoesNotContain(gone.Id, index, StringComparison.Ordinal);
        Assert.DoesNotContain(emptied.Id, index, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sound_files_the_list_does_not_know_about_are_taken_on_when_they_really_are_sounds()
    {
        var wavId = LibraryRig.NewId();
        var mp3Id = LibraryRig.NewId();
        var oggId = LibraryRig.NewId();
        _rig.Place(wavId + ".wav", TestSounds.Wav(0.5));
        _rig.Place(mp3Id + ".mp3", TestSounds.Mp3());
        _rig.Place(oggId + ".ogg", TestSounds.Ogg());

        var library = await _rig.RestartAsync();

        Assert.Equal(3, library.Count);
        var wav = library.List().Single(r => r.Id == wavId);
        Assert.Equal(RecordingSource.Recorded, wav.Source);
        Assert.Equal(500, wav.DurationMs);
        foreach (var (id, format) in new[] { (mp3Id, "mp3"), (oggId, "ogg") })
        {
            var recording = library.List().Single(r => r.Id == id);
            Assert.Equal(format, recording.Format);
            Assert.Equal(RecordingSource.Soundboard, recording.Source);
            Assert.Null(recording.DurationMs);
            Assert.Equal(Recovered, recording.Name);
        }
    }

    [Fact]
    public async Task Other_files_in_the_folder_are_not_taken_on_and_are_left_alone()
    {
        var strays = new[]
        {
            _rig.Place(LibraryRig.NewId() + ".wav", TestSounds.Png()),
            _rig.Place(LibraryRig.NewId() + ".mp3", TestSounds.Wav()),
            _rig.Place(LibraryRig.NewId() + ".wavx", TestSounds.Wav()),
            _rig.Place(LibraryRig.UpperId + ".wav", TestSounds.Wav()),
            _rig.Place("notes.txt", TestSounds.Words()),
            _rig.Place("other.tmp", TestSounds.Words()),
            _rig.Place(LibraryRig.NewId() + ".wav", []),
        };

        var library = await _rig.RestartAsync();

        Assert.Equal(0, library.Count);
        Assert.All(strays, stray => Assert.True(File.Exists(stray), stray));
    }

    [Fact]
    public async Task A_copy_that_was_never_finished_is_cleared_away_but_other_temporary_files_are_not()
    {
        var unfinished = _rig.Place(LibraryRig.NewId() + ".tmp", TestSounds.Wav());
        var other = _rig.Place("other.tmp", TestSounds.Words());

        var library = await _rig.RestartAsync();

        Assert.Equal(0, library.Count);
        Assert.False(File.Exists(unfinished));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task An_id_that_Stream_Studio_did_not_make_never_gets_near_a_file()
    {
        var real = await _rig.KeepAsync("Real");
        var decoy = _rig.Source("decoy.wav", TestSounds.Wav(0.5, 800));
        var realBytes = File.ReadAllBytes(_rig.Master(real));
        var decoyBytes = File.ReadAllBytes(decoy);
        var changes = LibraryRig.Watch(_rig.Library);
        var hostile = new string?[]
        {
            "",
            " ",
            "..",
            @"..\outside",
            "../outside",
            decoy,
            Path.GetFileNameWithoutExtension(decoy),
            LibraryRig.UpperId,
            real.Id[..31],
            real.Id + "0",
            real.Id + " ",
            real.Id + "\n",
            "g" + real.Id[1..],
            real.Id + "\0",
            real.Id + ".wav",
            real.Id + @"\..\" + real.Id,
            null,
        };

        foreach (var id in hostile)
        {
            Assert.Equal(RecordingProblem.NotFound, (await _rig.Library.RenameAsync(id!, "Hacked")).Problem);
            Assert.Equal(RecordingProblem.NotFound, (await _rig.Library.DeleteAsync(id!)).Problem);
            Assert.Equal(RecordingProblem.NotFound, (await _rig.Library.OpenForUseAsync(id!)).Problem);
            Assert.Equal(RecordingProblem.NotFound, (await _rig.Library.ReadAudioAsync(id!)).Problem);
        }

        Assert.Equal(0, changes.Count);
        Assert.Equal(new[] { "Real" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(realBytes, File.ReadAllBytes(_rig.Master(real)));
        Assert.Equal(decoyBytes, File.ReadAllBytes(decoy));
    }

    [Fact]
    public async Task A_list_that_is_locked_is_left_exactly_as_it_is_and_is_tried_again_in_a_few_seconds()
    {
        await _rig.KeepAsync("Earlier");
        var before = File.ReadAllBytes(_rig.Index);
        var again = _rig.Restart();
        var changes = LibraryRig.Watch(again);
        var fresh = _rig.Source("fresh.wav", TestSounds.Wav(0.5, 600));

        using (new FileStream(_rig.Index, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await again.PrepareAsync();

            Assert.False(again.IsLoaded);
            Assert.Equal(0, changes.Count);
            Assert.Equal(RecordingProblem.CouldNotAccess, (await again.AddAsync(fresh, "New")).Problem);
            Assert.Equal(RecordingProblem.CouldNotAccess, (await again.RenameAsync(LibraryRig.SomeId, "Nobody")).Problem);
            Assert.Equal(RecordingProblem.CouldNotAccess, (await again.DeleteAsync(LibraryRig.SomeId)).Problem);
            Assert.Equal(RecordingProblem.CouldNotAccess, (await again.OpenForUseAsync(LibraryRig.SomeId)).Problem);
            Assert.Equal(RecordingProblem.CouldNotAccess, (await again.ReadAudioAsync(LibraryRig.SomeId)).Problem);
        }

        Assert.Equal(before, File.ReadAllBytes(_rig.Index));
        Assert.Equal(RecordingProblem.CouldNotAccess, (await again.AddAsync(fresh, "New")).Problem);
        Assert.False(again.IsLoaded);

        _rig.Time.Advance(TimeSpan.FromSeconds(5));
        var added = await again.AddAsync(fresh, "New");

        Assert.True(added.Ok);
        Assert.True(again.IsLoaded);
        Assert.Equal(new[] { "New", "Earlier" }, LibraryRig.Names(again));
        Assert.Single(_rig.Log.Messages, message => message.Contains("couldn't be opened", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_where_the_folder_should_be_is_put_up_with()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_rig.Folder)!);
        File.WriteAllText(_rig.Folder, "in the way");

        await _rig.Library.PrepareAsync();
        var result = await _rig.Library.AddAsync(_rig.Source("take.wav", TestSounds.Wav()), "Take");
        var import = await _rig.Library.ImportFilesAsync([new ImportCandidate(_rig.Source("song.mp3", TestSounds.Mp3()), "Song")]);

        Assert.False(_rig.Library.IsLoaded);
        Assert.Equal(RecordingProblem.CouldNotAccess, result.Problem);
        Assert.Equal(RecordingProblem.CouldNotAccess, import.Problem);
        Assert.Equal(0, import.Added);
        Assert.Equal("in the way", File.ReadAllText(_rig.Folder));
    }

    [Fact]
    public async Task A_list_that_cannot_be_saved_leaves_no_sound_behind_and_works_again_once_it_can()
    {
        await _rig.Library.PrepareAsync();
        Directory.CreateDirectory(_rig.Index);
        var path = _rig.Source("take.wav", TestSounds.Wav());

        var result = await _rig.Library.AddAsync(path, "Take");

        Assert.Equal(RecordingProblem.CouldNotAccess, result.Problem);
        Assert.Equal(0, _rig.Library.Count);
        Assert.Empty(Directory.GetFiles(_rig.Folder, "*.wav"));
        Assert.DoesNotContain(Directory.GetFiles(_rig.Folder, "*.tmp"), file => RecordingFiles.IsValidId(Path.GetFileNameWithoutExtension(file)));
        Assert.Contains("couldn't be saved", _rig.Log.AllText, StringComparison.Ordinal);

        Directory.Delete(_rig.Index);

        Assert.True((await _rig.Library.AddAsync(path, "Take")).Ok);
        Assert.Equal(new[] { "Take" }, LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task A_name_that_cannot_be_saved_goes_back_to_what_it_was()
    {
        var kept = await _rig.KeepAsync("Before");
        File.Delete(_rig.Index);
        File.Delete(_rig.Index + ".bak");
        Directory.CreateDirectory(_rig.Index);
        var changes = LibraryRig.Watch(_rig.Library);

        var result = await _rig.Library.RenameAsync(kept.Id, "After");

        Assert.Equal(RecordingProblem.CouldNotAccess, result.Problem);
        Assert.Equal(new[] { "Before" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(0, changes.Count);
    }
}
