using System.Globalization;
using System.Reflection;
using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Presentation.Recording;

/// <summary>The words and numbers of My recordings: the button, each line of the list, sizes, lengths, dates and problems.</summary>
public sealed class RecordingsPickerPresenterTests
{
    private const string Sep = " \u00B7 ";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly DateTimeOffset Now = new(2025, 3, 10, 15, 0, 0, TimeSpan.Zero);

    private static readonly string[] TechnicalWords = ["exception", "0x", "json", "hresult", "null", "guid", "library", "error code"];

    private static SavedRecording Item(
        int? durationMs = 7_000,
        long bytes = 348_160,
        string format = "wav",
        RecordingSource source = RecordingSource.Recorded,
        DateTimeOffset? savedAt = null) =>
        new("0123456789abcdef0123456789abcdef", "Boss intro", savedAt ?? Now, bytes, durationMs, format, source);

    private static string Details(SavedRecording item, bool canPlay = true) =>
        RecordingsPickerPresenter.Details(item, Now, TimeZoneInfo.Utc, Invariant, canPlay);

    private static string Say(int found, int added, int alreadyThere, int skipped, RecordingProblem? problem = null) =>
        RecordingsPickerPresenter.ImportText(new ImportOutcome(found, added, alreadyThere, skipped, problem));

    private static void AssertPlain(string text, string label)
    {
        foreach (var word in TechnicalWords)
        {
            Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{label} should not say \"{word}\": {text}");
        }
    }

    [Theory]
    [InlineData(0, "My recordings")]
    [InlineData(-3, "My recordings")]
    [InlineData(1, "My recordings (1)")]
    [InlineData(12, "My recordings (12)")]
    public void The_button_next_to_Record_shows_how_many_recordings_there_are(int count, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.ButtonText(count));

    [Theory]
    [InlineData(0, "0 recordings")]
    [InlineData(1, "1 recording")]
    [InlineData(2, "2 recordings")]
    [InlineData(-4, "0 recordings")]
    public void Recordings_are_counted_in_words(int count, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.Count(count));

    [Theory]
    [InlineData(0, "Use 0 recordings")]
    [InlineData(1, "Use 1 recording")]
    [InlineData(3, "Use 3 recordings")]
    [InlineData(-1, "Use 0 recordings")]
    public void The_button_that_uses_the_ticked_recordings_says_how_many(int count, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.UseSelectedLabel(count));

    [Fact]
    public void Buttons_on_a_recording_say_which_recording_they_are_for()
    {
        const string name = "Boss {intro} 100%";

        Assert.Equal("Play Boss {intro} 100%", RecordingsPickerPresenter.PlayName(name));
        Assert.Equal("Stop Boss {intro} 100%", RecordingsPickerPresenter.StopName(name));
        Assert.Equal("Use Boss {intro} 100%", RecordingsPickerPresenter.UseName(name));
        Assert.Equal("Rename Boss {intro} 100%", RecordingsPickerPresenter.RenameName(name));
        Assert.Equal("Delete Boss {intro} 100%", RecordingsPickerPresenter.DeleteName(name));
        Assert.Equal("Choose Boss {intro} 100%", RecordingsPickerPresenter.ChooseName(name));
        Assert.Equal("Playing Boss {intro} 100%", RecordingsPickerPresenter.PlayingAnnouncement(name));
    }

    [Fact]
    public void The_buttons_are_named_in_plain_words()
    {
        Assert.Equal("My recordings", RecordingsPickerPresenter.Title);
        Assert.Equal("Play", RecordingsPickerPresenter.PlayLabel);
        Assert.Equal("Stop", RecordingsPickerPresenter.StopLabel);
        Assert.Equal("Playing", RecordingsPickerPresenter.PlayingLabel);
        Assert.Equal("Rename", RecordingsPickerPresenter.RenameLabel);
        Assert.Equal("Save", RecordingsPickerPresenter.SaveLabel);
        Assert.Equal("Cancel", RecordingsPickerPresenter.CancelLabel);
        Assert.Equal("Delete", RecordingsPickerPresenter.DeleteLabel);
        Assert.Equal("Keep it", RecordingsPickerPresenter.KeepItLabel);
        Assert.Equal("Use", RecordingsPickerPresenter.UseLabel);
        Assert.Equal("Close", RecordingsPickerPresenter.CloseLabel);
    }

    [Fact]
    public void An_empty_list_says_what_to_do_in_plain_words()
    {
        Assert.Equal("No recordings yet. Press Record to make one.", RecordingsPickerPresenter.EmptyText);
        Assert.Contains("soundboard", RecordingsPickerPresenter.EmptyImportHint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Loading your recordings\u2026", RecordingsPickerPresenter.Loading);
    }

    [Fact]
    public void Deleting_asks_first_and_says_sounds_already_added_keep_working()
    {
        Assert.StartsWith("Delete this recording?", RecordingsPickerPresenter.DeleteQuestion, StringComparison.Ordinal);
        Assert.Contains("keep working", RecordingsPickerPresenter.DeleteQuestion, StringComparison.Ordinal);
    }

    [Fact]
    public void Importing_from_the_soundboard_says_the_soundboard_is_not_changed()
    {
        Assert.Equal("Import from soundboard", RecordingsPickerPresenter.ImportLabel);
        Assert.Equal("From your soundboard", RecordingsPickerPresenter.FromSoundboard);
        Assert.Contains("isn't changed", RecordingsPickerPresenter.ImportHint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0L, "1 KB")]
    [InlineData(-5L, "1 KB")]
    [InlineData(1L, "1 KB")]
    [InlineData(1_024L, "1 KB")]
    [InlineData(100_000L, "98 KB")]
    [InlineData(348_160L, "340 KB")]
    [InlineData(1_022_976L, "999 KB")]
    [InlineData(1_023_999L, "1.0 MB")]
    [InlineData(1_048_576L, "1.0 MB")]
    [InlineData(1_500_000L, "1.4 MB")]
    [InlineData(4_194_304L, "4.0 MB")]
    [InlineData(11_520_044L, "11.0 MB")]
    [InlineData(1_048_576_000L, "1.0 GB")]
    [InlineData(1_073_741_824L, "1.0 GB")]
    [InlineData(5_905_580_032L, "5.5 GB")]
    public void A_size_reads_the_way_Windows_shows_it_and_never_says_1000_of_anything(long bytes, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.Size(bytes));

    [Fact]
    public void An_enormous_size_still_has_words()
    {
        Assert.EndsWith(" GB", RecordingsPickerPresenter.Size(long.MaxValue), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-5L, "less than a second")]
    [InlineData(0L, "less than a second")]
    [InlineData(999L, "less than a second")]
    [InlineData(1_000L, "1 second")]
    [InlineData(1_499L, "1 second")]
    [InlineData(1_500L, "2 seconds")]
    [InlineData(7_000L, "7 seconds")]
    [InlineData(59_499L, "59 seconds")]
    [InlineData(59_500L, "1 minute")]
    [InlineData(60_000L, "1 minute")]
    [InlineData(61_000L, "1 minute 1 second")]
    [InlineData(65_000L, "1 minute 5 seconds")]
    [InlineData(120_000L, "2 minutes")]
    [InlineData(125_000L, "2 minutes 5 seconds")]
    public void A_length_is_said_in_words_so_it_reads_well_aloud(long milliseconds, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.SpokenLength(milliseconds));

    [Theory]
    [InlineData("2025-03-10T00:00:00Z", "Recorded today")]
    [InlineData("2025-03-10T14:59:00Z", "Recorded today")]
    [InlineData("2025-03-09T23:59:00Z", "Recorded yesterday")]
    [InlineData("2025-03-09T00:00:00Z", "Recorded yesterday")]
    [InlineData("2025-03-08T12:00:00Z", "Recorded Mar 8")]
    [InlineData("2025-01-01T09:00:00Z", "Recorded Jan 1")]
    [InlineData("2024-12-31T09:00:00Z", "Recorded Dec 31, 2024")]
    [InlineData("2025-03-11T09:00:00Z", "Recorded Mar 11")]
    public void A_date_says_today_yesterday_or_the_day(string savedAt, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.When(DateTimeOffset.Parse(savedAt, Invariant), Now, TimeZoneInfo.Utc, Invariant));

    [Fact]
    public void A_day_is_worked_out_in_her_own_time_zone()
    {
        var pacific = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-8), "Test", "Test");
        var afterMidnightInUtc = new DateTimeOffset(2025, 3, 10, 3, 0, 0, TimeSpan.Zero);
        var lateNightInUtc = new DateTimeOffset(2025, 3, 5, 7, 30, 0, TimeSpan.Zero);

        Assert.Equal("Recorded today", RecordingsPickerPresenter.When(afterMidnightInUtc, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Recorded yesterday", RecordingsPickerPresenter.When(afterMidnightInUtc, Now, pacific, Invariant));
        Assert.Equal("Recorded Mar 5", RecordingsPickerPresenter.When(lateNightInUtc, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Recorded Mar 4", RecordingsPickerPresenter.When(lateNightInUtc, Now, pacific, Invariant));
    }

    [Fact]
    public void A_recording_is_described_by_its_length_size_and_day()
    {
        Assert.Equal("7 seconds" + Sep + "340 KB" + Sep + "Recorded today", Details(Item()));
    }

    [Fact]
    public void A_sound_brought_in_from_the_soundboard_says_so_instead_of_giving_a_day()
    {
        Assert.Equal("7 seconds" + Sep + "340 KB" + Sep + "From your soundboard", Details(Item(source: RecordingSource.Soundboard)));
    }

    [Fact]
    public void A_sound_that_cannot_be_previewed_says_so()
    {
        var item = Item(durationMs: null, format: "mp3", source: RecordingSource.Soundboard);

        Assert.Equal("MP3 sound" + Sep + "340 KB" + Sep + "From your soundboard" + Sep + "No preview", Details(item, canPlay: false));
    }

    [Fact]
    public void A_very_short_recording_starts_its_line_with_a_capital()
    {
        Assert.Equal("Less than a second" + Sep + "1 KB" + Sep + "Recorded today", Details(Item(durationMs: 0, bytes: 44)));
    }

    [Theory]
    [InlineData("wav", "WAV sound")]
    [InlineData("mp3", "MP3 sound")]
    [InlineData("ogg", "OGG sound")]
    [InlineData("flac", "Sound")]
    public void A_sound_with_no_known_length_says_what_kind_it_is(string format, string expected) =>
        Assert.Equal(expected + Sep + "340 KB" + Sep + "Recorded today", Details(Item(durationMs: null, format: format)));

    [Fact]
    public void The_short_form_uses_the_clock_and_culture_of_the_computer_without_changing_the_words()
    {
        var details = RecordingsPickerPresenter.Details(Item(source: RecordingSource.Soundboard), canPlay: false);

        Assert.Equal("7 seconds" + Sep + "340 KB" + Sep + "From your soundboard" + Sep + "No preview", details);
    }

    [Fact]
    public void Describing_nothing_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.Details(null!, Now, TimeZoneInfo.Utc, Invariant, true));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.Details(Item(), Now, null!, Invariant, true));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.Details(Item(), Now, TimeZoneInfo.Utc, null!, true));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.When(Now, Now, null!, Invariant));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.When(Now, Now, TimeZoneInfo.Utc, null!));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.Summary(null!));
        Assert.Throws<ArgumentNullException>(() => RecordingsPickerPresenter.ImportText(null!));
    }

    [Fact]
    public void With_no_recordings_the_summary_says_nothing()
    {
        Assert.Equal(string.Empty, RecordingsPickerPresenter.Summary([]));
    }

    [Fact]
    public void The_summary_gives_the_count_the_total_length_and_the_total_size()
    {
        var items = new[]
        {
            Item(durationMs: 5_000, bytes: 1_048_576),
            Item(durationMs: 40_000, bytes: 2_097_152),
            Item(durationMs: 20_000, bytes: 1_048_576),
        };

        Assert.Equal("3 recordings, 1 minute 5 seconds long, 4.0 MB in all", RecordingsPickerPresenter.Summary(items));
    }

    [Fact]
    public void A_single_recording_is_summed_up_without_saying_in_all()
    {
        Assert.Equal("1 recording, 7 seconds long, 340 KB", RecordingsPickerPresenter.Summary([Item()]));
    }

    [Fact]
    public void When_a_length_is_not_known_the_summary_leaves_the_total_length_out()
    {
        var items = new[]
        {
            Item(durationMs: 5_000, bytes: 1_048_576),
            Item(durationMs: null, format: "mp3", bytes: 1_048_576),
        };

        Assert.Equal("2 recordings, 2.0 MB in all", RecordingsPickerPresenter.Summary(items));
    }

    [Theory]
    [InlineData(RecordingProblem.NotFound, "That recording isn't in My recordings any more.")]
    [InlineData(RecordingProblem.NotASound, "That isn't a sound My recordings can keep.")]
    [InlineData(RecordingProblem.DiskFull, "There isn't enough room on the drive.")]
    [InlineData(RecordingProblem.CouldNotAccess, "Windows wouldn't let Stream Studio use the recordings folder.")]
    [InlineData(RecordingProblem.LibraryFull, "My recordings is full. Delete some you don't need.")]
    [InlineData(RecordingProblem.TooBig, "That recording is too big to play here.")]
    [InlineData(RecordingProblem.CouldNotPlay, "Couldn't play that recording. Check where your sound comes out.")]
    [InlineData(RecordingProblem.CannotPreview, "There's no preview for this kind of sound, but you can still use it.")]
    public void Each_problem_is_explained_in_plain_words(RecordingProblem problem, string expected) =>
        Assert.Equal(expected, RecordingsPickerPresenter.ProblemText(problem));

    [Fact]
    public void Each_problem_has_words_of_its_own_and_none_falls_back_to_the_general_message()
    {
        var problems = Enum.GetValues<RecordingProblem>();

        var words = problems.Select(RecordingsPickerPresenter.ProblemText).ToList();

        Assert.All(words, w => Assert.False(string.IsNullOrWhiteSpace(w)));
        Assert.Equal(problems.Length, words.Distinct().Count());
        Assert.DoesNotContain(RecordingsPickerPresenter.Unexpected, words);
    }

    [Fact]
    public void A_problem_nobody_planned_for_gets_the_general_message()
    {
        Assert.Equal(RecordingsPickerPresenter.Unexpected, RecordingsPickerPresenter.ProblemText((RecordingProblem)999));
    }

    [Fact]
    public void Every_problem_message_is_a_plain_sentence()
    {
        foreach (var problem in Enum.GetValues<RecordingProblem>())
        {
            var problemText = RecordingsPickerPresenter.ProblemText(problem);
            var notKept = RecordingsPickerPresenter.NotKeptText(problem);

            AssertPlain(problemText, problem.ToString());
            AssertPlain(notKept, problem.ToString());
            Assert.EndsWith(".", problemText, StringComparison.Ordinal);
            Assert.EndsWith(".", notKept, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_recording_that_could_not_be_kept_says_so_and_why()
    {
        Assert.Equal(
            "This recording couldn't be saved in My recordings. There isn't enough room on the drive.",
            RecordingsPickerPresenter.NotKeptText(RecordingProblem.DiskFull));
    }

    [Fact]
    public void Every_recording_that_could_not_be_kept_starts_with_the_same_sentence_and_ends_with_the_reason()
    {
        Assert.All(Enum.GetValues<RecordingProblem>(), problem =>
        {
            var text = RecordingsPickerPresenter.NotKeptText(problem);

            Assert.StartsWith("This recording couldn't be saved in My recordings. ", text, StringComparison.Ordinal);
            Assert.EndsWith(RecordingsPickerPresenter.ProblemText(problem), text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Importing_from_an_empty_soundboard_says_there_is_nothing_to_bring_in()
    {
        Assert.Equal("Your soundboard doesn't have any sounds yet.", Say(0, 0, 0, 0));
    }

    [Fact]
    public void Importing_what_is_all_there_already_says_so()
    {
        Assert.Equal("Everything on your soundboard is already in My recordings.", Say(3, 0, 3, 0));
    }

    [Theory]
    [InlineData(1, "Added 1 sound from your soundboard.")]
    [InlineData(3, "Added 3 sounds from your soundboard.")]
    public void Importing_new_sounds_says_how_many_were_added(int added, string expected) =>
        Assert.Equal(expected, Say(added, added, 0, 0));

    [Fact]
    public void Importing_a_mixture_says_what_happened_to_each_part()
    {
        Assert.Equal(
            "Added 2 sounds from your soundboard. 2 were already in My recordings. 1 couldn't be read, so it was skipped.",
            Say(5, 2, 2, 1));
        Assert.Equal(
            "Added 1 sound from your soundboard. 1 was already in My recordings. 2 couldn't be read, so they were skipped.",
            Say(4, 1, 1, 2));
    }

    [Fact]
    public void Importing_when_nothing_new_could_be_added_says_so()
    {
        Assert.Equal(
            "Nothing new was added from your soundboard. 2 couldn't be read, so they were skipped.",
            Say(2, 0, 0, 2));
        Assert.Equal(
            "Nothing new was added from your soundboard. 2 were already in My recordings. 1 couldn't be read, so it was skipped.",
            Say(3, 0, 2, 1));
    }

    [Fact]
    public void Importing_that_hit_a_problem_says_what_it_was_without_blaming_the_sounds()
    {
        Assert.Equal(
            "Couldn't add your soundboard sounds. 3 were skipped. Windows wouldn't let Stream Studio use the recordings folder.",
            Say(3, 0, 0, 3, RecordingProblem.CouldNotAccess));
        Assert.Equal(
            "Added 2 sounds from your soundboard, but not all of them. 1 was skipped. My recordings is full. Delete some you don't need.",
            Say(3, 2, 0, 1, RecordingProblem.LibraryFull));
        Assert.Equal(
            "Couldn't add your soundboard sounds. There isn't enough room on the drive.",
            RecordingsPickerPresenter.ImportText(ImportOutcome.Failed(RecordingProblem.DiskFull)));
    }

    [Fact]
    public void Every_message_about_importing_is_plain()
    {
        var outcomes = new[]
        {
            Say(0, 0, 0, 0),
            Say(3, 0, 3, 0),
            Say(3, 3, 0, 0),
            Say(5, 2, 2, 1),
            Say(2, 0, 0, 2),
            Say(3, 0, 0, 3, RecordingProblem.CouldNotAccess),
            Say(3, 2, 0, 1, RecordingProblem.LibraryFull),
            RecordingsPickerPresenter.ImportText(ImportOutcome.Failed(RecordingProblem.DiskFull)),
        };

        Assert.All(outcomes, text =>
        {
            AssertPlain(text, text);
            Assert.EndsWith(".", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Every_fixed_word_is_plain_one_line_and_free_of_technical_terms()
    {
        var words = typeof(RecordingsPickerPresenter)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (field.Name, Text: (string)field.GetRawConstantValue()!))
            .ToList();

        Assert.NotEmpty(words);
        foreach (var (name, text) in words)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), name);
            Assert.Equal(text.Trim(), text);
            Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
            AssertPlain(text, name);
        }
    }
}
