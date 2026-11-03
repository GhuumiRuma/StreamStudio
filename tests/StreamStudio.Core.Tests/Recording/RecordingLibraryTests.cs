using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// My recordings as the rest of the app uses it: keep a sound, list it, rename it, delete it, use it, play it. All of it
/// is on real files in a folder made for each test.
/// </summary>
public sealed class RecordingLibraryTests : IDisposable
{
    private readonly LibraryRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task A_kept_sound_is_listed_with_its_name_length_and_size()
    {
        var wav = TestSounds.Wav(0.5);
        var path = _rig.Source("take.wav", wav);

        var result = await _rig.Library.AddAsync(path, "Boss pull");

        Assert.True(result.Ok);
        var kept = result.Recording!;
        Assert.True(RecordingFiles.IsValidId(kept.Id));
        Assert.Equal("Boss pull", kept.Name);
        Assert.Equal("wav", kept.Format);
        Assert.Equal(RecordingSource.Recorded, kept.Source);
        Assert.Equal(500, kept.DurationMs);
        Assert.Equal(wav.Length, kept.Bytes);
        Assert.Equal(LibraryRig.Start, kept.SavedAt);
        Assert.Equal(kept, Assert.Single(_rig.Library.List()));
        Assert.Equal(1, _rig.Library.Count);
        Assert.Equal(wav, File.ReadAllBytes(_rig.Master(kept)));
        Assert.Equal(wav, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Sounds_are_listed_newest_first()
    {
        await _rig.KeepAsync("First");
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        await _rig.KeepAsync("Second", hz: 500);
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        await _rig.KeepAsync("Third", hz: 600);

        Assert.Equal(new[] { "Third", "Second", "First" }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task A_sound_kept_at_the_very_same_moment_goes_in_front()
    {
        await _rig.KeepAsync("First");
        await _rig.KeepAsync("Second", hz: 500);

        Assert.Equal(new[] { "Second", "First" }, LibraryRig.Names(_rig.Library));
    }

    [Theory]
    [InlineData("CON", "My CON")]
    [InlineData("", "My recording")]
    [InlineData("   ", "My recording")]
    [InlineData("Boss: phase 2?", "Boss phase 2")]
    [InlineData("nul.txt", "My nul.txt")]
    [InlineData("so long...", "so long")]
    public async Task A_name_is_made_safe_when_a_sound_is_kept(string given, string expected)
    {
        var kept = await _rig.KeepAsync(given);

        Assert.Equal(expected, kept.Name);
        Assert.Equal(expected, Assert.Single(_rig.Library.List()).Name);
    }

    [Fact]
    public async Task A_very_long_name_is_cut_to_sixty_characters()
    {
        var kept = await _rig.KeepAsync(new string('x', 100));

        Assert.Equal(new string('x', RecordingNames.MaxLength), kept.Name);
    }

    [Fact]
    public async Task Files_that_are_not_recordings_are_not_kept()
    {
        var notRecordings = new Dictionary<string, string>
        {
            ["an empty file"] = _rig.Source("empty.wav", []),
            ["a picture"] = _rig.Source("picture.wav", TestSounds.Png()),
            ["a music file"] = _rig.Source("song.wav", TestSounds.Mp3()),
            ["a recording cut short"] = _rig.Source("short.wav", TestSounds.Wav(0.5)[..1000]),
            ["a sound at another rate"] = _rig.Source("other.wav", TestSounds.OtherWav(44100, 2, 4410)),
            ["a file that isn't there"] = Path.Combine(_rig.Sources, "missing.wav"),
            ["no file at all"] = " ",
        };

        foreach (var (what, path) in notRecordings)
        {
            var result = await _rig.Library.AddAsync(path, "Nope");

            Assert.False(result.Ok, what);
            Assert.Equal(RecordingProblem.NotASound, result.Problem);
        }

        Assert.Equal(0, _rig.Library.Count);
        Assert.Empty(Directory.GetFiles(_rig.Folder));
    }

    [Fact]
    public async Task Keeping_stops_at_the_limit_and_says_so()
    {
        var small = _rig.Restart(maxRecordings: 2);
        await _rig.KeepAsync("One", library: small);
        await _rig.KeepAsync("Two", hz: 500, library: small);

        var third = await small.AddAsync(_rig.Source("third.wav", TestSounds.Wav(0.5, 600)), "Three");

        Assert.Equal(RecordingProblem.LibraryFull, third.Problem);
        Assert.Equal(2, small.Count);
        Assert.Equal(2, Directory.GetFiles(_rig.Folder, "*.wav").Length);
    }

    [Fact]
    public async Task A_sound_that_windows_will_not_open_is_not_kept_and_says_why()
    {
        var path = _rig.Source("held.wav", TestSounds.Wav());

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await _rig.Library.AddAsync(path, "Held");

            Assert.Equal(RecordingProblem.CouldNotAccess, result.Problem);
        }

        Assert.Equal(0, _rig.Library.Count);
        Assert.Empty(Directory.GetFiles(_rig.Folder));
    }

    [Fact]
    public async Task A_new_name_is_kept_and_remembered_and_the_file_stays_where_it_is()
    {
        var kept = await _rig.KeepAsync("Old name");
        var changes = LibraryRig.Watch(_rig.Library);

        var result = await _rig.Library.RenameAsync(kept.Id, "New name");

        Assert.True(result.Ok);
        Assert.Equal("New name", result.Recording!.Name);
        Assert.Equal(new[] { "New name" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(1, changes.Count);
        Assert.True(File.Exists(_rig.Master(kept)));
        Assert.Equal(new[] { "New name" }, LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Theory]
    [InlineData("", "My recording")]
    [InlineData("CON", "My CON")]
    [InlineData("COM1.txt", "My COM1.txt")]
    [InlineData("Boss/phase\\two", "Boss phase two")]
    public async Task A_new_name_is_made_safe_too(string given, string expected)
    {
        var kept = await _rig.KeepAsync("Old name");

        var result = await _rig.Library.RenameAsync(kept.Id, given);

        Assert.True(result.Ok);
        Assert.Equal(expected, result.Recording!.Name);
        Assert.Equal(expected, Assert.Single(_rig.Library.List()).Name);
    }

    [Fact]
    public async Task A_very_long_new_name_is_cut_to_sixty_characters()
    {
        var kept = await _rig.KeepAsync("Short");

        var result = await _rig.Library.RenameAsync(kept.Id, new string('y', 200));

        Assert.Equal(new string('y', RecordingNames.MaxLength), result.Recording!.Name);
    }

    [Fact]
    public async Task Renaming_to_the_same_name_changes_nothing_and_says_nothing()
    {
        var kept = await _rig.KeepAsync("Same");
        var changes = LibraryRig.Watch(_rig.Library);
        var before = File.ReadAllBytes(_rig.Index);

        var result = await _rig.Library.RenameAsync(kept.Id, "  Same  ");

        Assert.True(result.Ok);
        Assert.Equal(0, changes.Count);
        Assert.Equal(before, File.ReadAllBytes(_rig.Index));
    }

    [Fact]
    public async Task Renaming_something_that_is_not_there_says_so()
    {
        await _rig.KeepAsync("Here");
        var changes = LibraryRig.Watch(_rig.Library);

        var result = await _rig.Library.RenameAsync(LibraryRig.SomeId, "Anything");

        Assert.Equal(RecordingProblem.NotFound, result.Problem);
        Assert.Equal(0, changes.Count);
        Assert.Equal(new[] { "Here" }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task Deleting_removes_that_sound_and_nothing_else()
    {
        var doomed = await _rig.KeepAsync("Doomed");
        var safe = await _rig.KeepAsync("Safe", hz: 500);
        var bystander = _rig.Place("notes.txt", TestSounds.Words());
        var elsewhere = _rig.Source("elsewhere.wav", TestSounds.Wav());
        var changes = LibraryRig.Watch(_rig.Library);

        var result = await _rig.Library.DeleteAsync(doomed.Id);

        Assert.True(result.Ok);
        Assert.False(File.Exists(_rig.Master(doomed)));
        Assert.True(File.Exists(_rig.Master(safe)));
        Assert.True(File.Exists(bystander));
        Assert.True(File.Exists(elsewhere));
        Assert.Equal(new[] { "Safe" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(1, changes.Count);
        Assert.Equal(new[] { "Safe" }, LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task Deleting_the_same_sound_twice_says_not_found_the_second_time()
    {
        var kept = await _rig.KeepAsync("Once");

        var first = await _rig.Library.DeleteAsync(kept.Id);
        var second = await _rig.Library.DeleteAsync(kept.Id);

        Assert.True(first.Ok);
        Assert.Equal(RecordingProblem.NotFound, second.Problem);
    }

    [Fact]
    public async Task A_sound_that_windows_will_not_let_go_of_stays_in_the_list()
    {
        var kept = await _rig.KeepAsync("Held");
        var changes = LibraryRig.Watch(_rig.Library);

        using (new FileStream(_rig.Master(kept), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await _rig.Library.DeleteAsync(kept.Id);

            Assert.Equal(RecordingProblem.CouldNotAccess, result.Problem);
            Assert.Equal(new[] { "Held" }, LibraryRig.Names(_rig.Library));
            Assert.Equal(0, changes.Count);
        }

        Assert.True((await _rig.Library.DeleteAsync(kept.Id)).Ok);
        Assert.Equal(0, _rig.Library.Count);
    }

    [Fact]
    public async Task Sounds_are_still_there_after_the_app_is_opened_again()
    {
        await _rig.KeepAsync("First");
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        var second = await _rig.KeepAsync("Second", hz: 500);
        await _rig.Library.RenameAsync(second.Id, "Second, renamed");
        _rig.Time.Advance(TimeSpan.FromMinutes(1));
        await _rig.KeepAsync("Third", hz: 600);

        var again = await _rig.RestartAsync();

        Assert.True(again.IsLoaded);
        Assert.Equal(_rig.Library.List().ToArray(), again.List().ToArray());
        Assert.Equal(new[] { "Third", "Second, renamed", "First" }, LibraryRig.Names(again));
    }

    [Fact]
    public async Task Before_it_is_read_the_list_is_empty_and_reading_it_is_announced_once()
    {
        var again = _rig.Restart();
        var changes = LibraryRig.Watch(again);
        Assert.False(again.IsLoaded);
        Assert.Equal(0, again.Count);
        Assert.Empty(again.List());

        await again.PrepareAsync();
        await again.PrepareAsync();

        Assert.True(again.IsLoaded);
        Assert.Equal(0, again.Count);
        Assert.Equal(1, changes.Count);
        Assert.True(Directory.Exists(_rig.Folder));
        Assert.False(File.Exists(_rig.Index));
    }

    [Fact]
    public async Task Asking_for_something_reads_the_list_first()
    {
        var kept = await _rig.KeepAsync("Kept");
        var again = _rig.Restart();

        var result = await again.RenameAsync(kept.Id, "Renamed");

        Assert.True(result.Ok);
        Assert.True(again.IsLoaded);
        Assert.Equal(new[] { "Renamed" }, LibraryRig.Names(again));
    }

    [Fact]
    public async Task Every_change_is_announced_once_after_the_list_has_been_updated()
    {
        var seen = new List<string[]>();
        _rig.Library.Changed += (_, _) =>
        {
            lock (seen)
            {
                seen.Add(LibraryRig.Names(_rig.Library));
            }
        };

        var kept = await _rig.KeepAsync("A");
        await _rig.Library.RenameAsync(kept.Id, "B");
        await _rig.Library.RenameAsync(LibraryRig.SomeId, "Nobody");
        await _rig.Library.DeleteAsync(LibraryRig.SomeId);
        await _rig.Library.DeleteAsync(kept.Id);

        Assert.Equal(3, seen.Count);
        Assert.Equal(new[] { "A" }, seen[0]);
        Assert.Equal(new[] { "B" }, seen[1]);
        Assert.Empty(seen[2]);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_stop_the_others_or_the_work()
    {
        var after = new ChangeCounter();
        _rig.Library.Changed += (_, _) => throw new InvalidOperationException("Secret listener failure");
        _rig.Library.Changed += (_, _) => after.Hit();

        await _rig.KeepAsync("Kept");

        Assert.Equal(1, after.Count);
        Assert.Equal(new[] { "Kept" }, LibraryRig.Names(_rig.Library));
        Assert.Contains("InvalidOperationException", _rig.Log.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret listener failure", _rig.Log.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_list_that_was_handed_out_does_not_change_afterwards()
    {
        var empty = _rig.Library.List();
        await _rig.KeepAsync("One");
        var one = _rig.Library.List();
        await _rig.KeepAsync("Two", hz: 500);

        Assert.Empty(empty);
        Assert.Equal(new[] { "One" }, one.Select(r => r.Name).ToArray());
        Assert.Equal(2, _rig.Library.Count);
    }

    [Fact]
    public async Task Many_sounds_kept_at_once_are_all_kept_and_in_the_same_order_afterwards()
    {
        var changes = LibraryRig.Watch(_rig.Library);
        var paths = Enumerable.Range(0, 20)
            .Select(i => _rig.Source($"s{i}.wav", TestSounds.Wav(0.05, 200 + i * 10)))
            .ToArray();

        var results = await Task.WhenAll(paths.Select((path, i) => _rig.Library.AddAsync(path, $"Sound {i}")));

        Assert.All(results, result => Assert.True(result.Ok, result.Problem?.ToString()));
        Assert.Equal(20, _rig.Library.Count);
        Assert.Equal(20, _rig.Library.List().Select(r => r.Id).Distinct().Count());
        Assert.Equal(20, changes.Count);
        Assert.Equal(20, Directory.GetFiles(_rig.Folder, "*.wav").Length);
        Assert.Equal(LibraryRig.Names(_rig.Library), LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task Keeping_renaming_and_deleting_at_once_leave_a_list_that_adds_up()
    {
        var existing = new List<SavedRecording>();
        for (var i = 0; i < 12; i++)
        {
            existing.Add(await _rig.KeepAsync($"Sound {i}", 0.05, 200 + i * 10));
        }

        var extra = Enumerable.Range(0, 6)
            .Select(i => _rig.Source($"extra{i}.wav", TestSounds.Wav(0.05, 900 + i * 10)))
            .ToArray();
        var work = new List<Task>();
        for (var i = 0; i < existing.Count; i++)
        {
            work.Add(i % 2 == 0
                ? _rig.Library.RenameAsync(existing[i].Id, $"Renamed {i}")
                : _rig.Library.DeleteAsync(existing[i].Id));
        }

        work.AddRange(extra.Select((path, i) => _rig.Library.AddAsync(path, $"Extra {i}")));
        await Task.WhenAll(work);

        var expected = new List<string>();
        for (var i = 0; i < 12; i += 2)
        {
            expected.Add($"Renamed {i}");
        }

        for (var i = 0; i < 6; i++)
        {
            expected.Add($"Extra {i}");
        }

        Assert.Equal(expected.Order().ToArray(), LibraryRig.Names(_rig.Library).Order().ToArray());
        Assert.Equal(12, Directory.GetFiles(_rig.Folder, "*.wav").Length);
        Assert.All(_rig.Library.List(), recording => Assert.True(File.Exists(_rig.Master(recording))));
        Assert.Equal(LibraryRig.Names(_rig.Library), LibraryRig.Names(await _rig.RestartAsync()));
    }

    [Fact]
    public async Task Using_a_sound_makes_a_temporary_copy_named_after_it_and_leaves_the_original_alone()
    {
        var wav = TestSounds.Wav(0.5);
        var kept = (await _rig.Library.AddAsync(_rig.Source("take.wav", wav), "Boss pull")).Recording!;
        var changes = LibraryRig.Watch(_rig.Library);

        var use = await _rig.Library.OpenForUseAsync(kept.Id);

        Assert.Null(use.Problem);
        var sound = use.Sound!;
        var folder = Path.GetDirectoryName(sound.FilePath)!;
        Assert.Equal(_rig.Paths.RecordingTempDir, Path.GetDirectoryName(folder));
        Assert.True(RecordingFiles.IsValidId(Path.GetFileName(folder)));
        Assert.Equal("Boss pull.wav", Path.GetFileName(sound.FilePath));
        Assert.Equal("Boss pull", sound.Name);
        Assert.Equal(wav, File.ReadAllBytes(sound.FilePath));
        Assert.Equal(0, changes.Count);

        File.WriteAllBytes(sound.FilePath, [1, 2, 3]);
        sound.Discard();

        Assert.False(File.Exists(sound.FilePath));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(wav, File.ReadAllBytes(_rig.Master(kept)));
        Assert.Equal(new[] { "Boss pull" }, LibraryRig.Names(_rig.Library));
    }

    [Fact]
    public async Task Using_a_sound_twice_makes_two_separate_copies()
    {
        var kept = await _rig.KeepAsync("Twice");
        var first = (await _rig.Library.OpenForUseAsync(kept.Id)).Sound!;
        var second = (await _rig.Library.OpenForUseAsync(kept.Id)).Sound!;

        Assert.NotEqual(first.FilePath, second.FilePath);
        first.Discard();

        Assert.False(File.Exists(first.FilePath));
        Assert.True(File.Exists(second.FilePath));
        second.Discard();
    }

    [Fact]
    public async Task Using_a_sound_whose_file_has_gone_says_so_and_takes_it_off_the_list()
    {
        var vanished = await _rig.KeepAsync("Vanished");
        var other = await _rig.KeepAsync("Still here", hz: 500);
        File.Delete(_rig.Master(vanished));
        var changes = LibraryRig.Watch(_rig.Library);

        var use = await _rig.Library.OpenForUseAsync(vanished.Id);

        Assert.Equal(RecordingProblem.NotFound, use.Problem);
        Assert.Null(use.Sound);
        Assert.Equal(new[] { "Still here" }, LibraryRig.Names(_rig.Library));
        Assert.Equal(1, changes.Count);
        Assert.DoesNotContain(vanished.Id, File.ReadAllText(_rig.Index), StringComparison.Ordinal);
        Assert.True(File.Exists(_rig.Master(other)));
    }

    [Fact]
    public async Task A_sound_can_be_read_for_playing_exactly_as_it_was_kept()
    {
        var wav = TestSounds.Wav(0.5);
        var kept = (await _rig.Library.AddAsync(_rig.Source("take.wav", wav), "Take")).Recording!;

        var audio = await _rig.Library.ReadAudioAsync(kept.Id);

        Assert.Null(audio.Problem);
        Assert.Equal(wav, audio.Data);
        Assert.Equal("wav", audio.Format);
        Assert.Equal(500, audio.DurationMs);
    }

    [Fact]
    public async Task A_sound_too_big_to_play_says_so_but_can_still_be_used()
    {
        var kept = await _rig.KeepAsync("Big");
        var small = await _rig.RestartAsync(maxPlayableBytes: 1000);

        var audio = await small.ReadAudioAsync(kept.Id);
        var use = await small.OpenForUseAsync(kept.Id);

        Assert.Equal(RecordingProblem.TooBig, audio.Problem);
        Assert.Null(audio.Data);
        Assert.Null(use.Problem);
        use.Sound!.Discard();
    }

    [Fact]
    public async Task Reading_a_sound_whose_file_has_gone_takes_it_off_the_list()
    {
        var vanished = await _rig.KeepAsync("Vanished");
        File.Delete(_rig.Master(vanished));
        var changes = LibraryRig.Watch(_rig.Library);

        var audio = await _rig.Library.ReadAudioAsync(vanished.Id);

        Assert.Equal(RecordingProblem.NotFound, audio.Problem);
        Assert.Equal(0, _rig.Library.Count);
        Assert.Equal(1, changes.Count);
    }

    [Fact]
    public async Task Nothing_in_the_log_names_a_sound_or_a_file()
    {
        var kept = await _rig.KeepAsync("Secret boss pull");
        await _rig.Library.RenameAsync(kept.Id, "Secret new name");
        var brought = _rig.Source("Secret-import.mp3", TestSounds.Mp3("secret"));
        await _rig.Library.ImportFilesAsync([new ImportCandidate(brought, "Secret imported name")]);
        (await _rig.Library.OpenForUseAsync(kept.Id)).Sound!.Discard();
        var held = _rig.Source("Secret-held.wav", TestSounds.Wav(0.5, 700));
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(RecordingProblem.CouldNotAccess, (await _rig.Library.AddAsync(held, "Secret held name")).Problem);
        }

        await _rig.Library.DeleteAsync(kept.Id);

        var log = _rig.Log.AllText;
        Assert.DoesNotContain("secret", log, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("kept in My recordings", log, StringComparison.Ordinal);
        Assert.Contains("renamed", log, StringComparison.Ordinal);
        Assert.Contains("deleted", log, StringComparison.Ordinal);
        Assert.Contains("brought into My recordings", log, StringComparison.Ordinal);
    }
}
