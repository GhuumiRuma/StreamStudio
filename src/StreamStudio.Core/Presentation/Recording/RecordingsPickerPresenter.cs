using System.Globalization;
using System.Text;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Presentation.Recording;

/// <summary>
/// The words and numbers of My recordings (0.14.0): the button next to Record, and the list that opens from it. It decides
/// what is said and how a size, a length and a date read, and nothing else, so it can be checked without a window.
/// </summary>
public static class RecordingsPickerPresenter
{
    public const string Title = "My recordings";
    public const string ButtonHint = "Use a sound you've recorded or brought in before";
    public const string Loading = "Loading your recordings…";
    public const string EmptyText = "No recordings yet. Press Record to make one.";
    public const string EmptyImportHint = "Already have sounds on your soundboard? You can bring them in here too.";
    public const string NothingOnSoundboard = "Your soundboard doesn't have any sounds yet.";
    public const string AllAlreadyThere = "Everything on your soundboard is already in My recordings.";
    public const string PlayLabel = "Play";
    public const string StopLabel = "Stop";
    public const string PlayingLabel = "Playing";
    public const string RenameLabel = "Rename";
    public const string NewNameLabel = "New name";
    public const string SaveLabel = "Save";
    public const string CancelLabel = "Cancel";
    public const string DeleteLabel = "Delete";
    public const string DeleteQuestion = "Delete this recording? Sounds you've already added keep working.";
    public const string KeepItLabel = "Keep it";
    public const string UseLabel = "Use";
    public const string CloseLabel = "Close";
    public const string ImportLabel = "Import from soundboard";
    public const string ImportingLabel = "Importing…";
    public const string ImportHint = "Copies the sounds on your soundboard into My recordings. Your soundboard isn't changed.";
    public const string FromSoundboard = "From your soundboard";
    public const string NoPreview = "No preview";
    public const string Unexpected = "Something went wrong with My recordings. Try again.";

    private const string Separator = " · ";

    /// <summary>The button next to Record: "My recordings (3)", or just "My recordings" when there are none.</summary>
    public static string ButtonText(int count) =>
        count > 0 ? $"{Title} ({count.ToString(CultureInfo.InvariantCulture)})" : Title;

    /// <summary>The button that adds the ticked recordings to a place that takes several sounds.</summary>
    public static string UseSelectedLabel(int count) =>
        count == 1 ? "Use 1 recording" : $"Use {Math.Max(0, count).ToString(CultureInfo.InvariantCulture)} recordings";

    /// <summary>How many recordings: "1 recording", "3 recordings".</summary>
    public static string Count(int count) =>
        count == 1 ? "1 recording" : $"{Math.Max(0, count).ToString(CultureInfo.InvariantCulture)} recordings";

    public static string PlayName(string name) => $"Play {name}";

    public static string StopName(string name) => $"Stop {name}";

    public static string UseName(string name) => $"Use {name}";

    public static string RenameName(string name) => $"Rename {name}";

    public static string DeleteName(string name) => $"Delete {name}";

    public static string ChooseName(string name) => $"Choose {name}";

    /// <summary>Read out when a recording starts playing, for people who can't see the "Playing" label.</summary>
    public static string PlayingAnnouncement(string name) => $"Playing {name}";

    /// <summary>The line under a recording's name: how long, how big, where it came from.</summary>
    public static string Details(SavedRecording item, bool canPlay) =>
        Details(item, DateTimeOffset.UtcNow, TimeZoneInfo.Local, CultureInfo.CurrentCulture, canPlay);

    /// <summary>The line under a recording's name: how long, how big, where it came from. A sound that can't be played here says so.</summary>
    public static string Details(SavedRecording item, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture, bool canPlay)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(culture);
        var parts = new List<string>(4)
        {
            item.DurationMs is { } milliseconds ? Capitalize(SpokenLength(milliseconds)) : KindOfSound(item.Format),
            Size(item.Bytes),
            item.Source == RecordingSource.Soundboard ? FromSoundboard : When(item.SavedAt, now, zone, culture),
        };
        if (!canPlay)
        {
            parts.Add(NoPreview);
        }

        return string.Join(Separator, parts);
    }

    /// <summary>All the recordings at a glance: "3 recordings, 1 minute 5 seconds long, 4.0 MB in all". Nothing for none.</summary>
    public static string Summary(IReadOnlyList<SavedRecording> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return string.Empty;
        }

        long bytes = 0;
        long milliseconds = 0;
        var everyLengthKnown = true;
        foreach (var item in items)
        {
            bytes += item.Bytes;
            if (item.DurationMs is { } length)
            {
                milliseconds += length;
            }
            else
            {
                everyLengthKnown = false;
            }
        }

        var parts = new List<string>(3) { Count(items.Count) };
        if (everyLengthKnown)
        {
            parts.Add(SpokenLength(milliseconds) + " long");
        }

        parts.Add(items.Count == 1 ? Size(bytes) : Size(bytes) + " in all");
        return string.Join(", ", parts);
    }

    /// <summary>A file size the way Windows shows it: 340 KB, 11.0 MB, 1.2 GB.</summary>
    public static string Size(long bytes)
    {
        var kilobytes = Math.Max(0, bytes) / 1024d;
        if (Math.Round(kilobytes) < 1000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, Math.Round(kilobytes)):0} KB");
        }

        var megabytes = kilobytes / 1024d;
        return Math.Round(megabytes, 1) < 1000
            ? string.Create(CultureInfo.InvariantCulture, $"{megabytes:0.0} MB")
            : string.Create(CultureInfo.InvariantCulture, $"{megabytes / 1024d:0.0} GB");
    }

    /// <summary>A length in words, so it reads well aloud: "less than a second", "7 seconds", "1 minute 5 seconds".</summary>
    public static string SpokenLength(long milliseconds)
    {
        if (milliseconds < 1000)
        {
            return "less than a second";
        }

        var seconds = (milliseconds + 500) / 1000;
        if (seconds < 60)
        {
            return Plural(seconds, "second");
        }

        var minutes = Plural(seconds / 60, "minute");
        var rest = seconds % 60;
        return rest == 0 ? minutes : $"{minutes} {Plural(rest, "second")}";
    }

    /// <summary>When a recording was made: "Recorded today", "Recorded yesterday", "Recorded Nov 2" (with the year when it isn't this one).</summary>
    public static string When(DateTimeOffset savedAt, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(culture);
        var saved = TimeZoneInfo.ConvertTime(savedAt, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone);
        var days = (today.Date - saved.Date).Days;
        if (days == 0)
        {
            return "Recorded today";
        }

        if (days == 1)
        {
            return "Recorded yesterday";
        }

        var format = saved.Year == today.Year ? "MMM d" : "MMM d, yyyy";
        return "Recorded " + saved.ToString(format, culture);
    }

    /// <summary>What's wrong, in plain words, with a name for the person who has to decide what to do next.</summary>
    public static string ProblemText(RecordingProblem problem) => problem switch
    {
        RecordingProblem.NotFound => "That recording isn't in My recordings any more.",
        RecordingProblem.NotASound => "That isn't a sound My recordings can keep.",
        RecordingProblem.DiskFull => "There isn't enough room on the drive.",
        RecordingProblem.CouldNotAccess => "Windows wouldn't let Stream Studio use the recordings folder.",
        RecordingProblem.LibraryFull => "My recordings is full. Delete some you don't need.",
        RecordingProblem.TooBig => "That recording is too big to play here.",
        RecordingProblem.CouldNotPlay => "Couldn't play that recording. Check where your sound comes out.",
        RecordingProblem.CannotPreview => "There's no preview for this kind of sound, but you can still use it.",
        _ => Unexpected,
    };

    /// <summary>Shown when a new recording couldn't also be kept in My recordings. It still goes to the page it was recorded for.</summary>
    public static string NotKeptText(RecordingProblem problem) =>
        "This recording couldn't be saved in My recordings. " + ProblemText(problem);

    /// <summary>What happened when the soundboard's sounds were brought in.</summary>
    public static string ImportText(ImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.Problem is null && outcome.Found == 0)
        {
            return NothingOnSoundboard;
        }

        if (outcome.Problem is null && outcome.Added == 0 && outcome.Skipped == 0)
        {
            return AllAlreadyThere;
        }

        var text = new StringBuilder();
        if (outcome.Added > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"Added {Plural(outcome.Added, "sound")} from your soundboard");
            text.Append(outcome.Problem is null ? "." : ", but not all of them.");
        }
        else
        {
            text.Append(outcome.Problem is null ? "Nothing new was added from your soundboard." : "Couldn't add your soundboard sounds.");
        }

        if (outcome.AlreadyThere > 0)
        {
            text.Append(outcome.AlreadyThere == 1 ? " 1 was already in My recordings." : $" {outcome.AlreadyThere.ToString(CultureInfo.InvariantCulture)} were already in My recordings.");
        }

        if (outcome.Skipped > 0)
        {
            // With a problem (a full or unreachable folder) the sounds weren't necessarily unreadable, so don't say they were.
            var skipped = outcome.Skipped.ToString(CultureInfo.InvariantCulture);
            if (outcome.Problem is null)
            {
                text.Append(outcome.Skipped == 1 ? " 1 couldn't be read, so it was skipped." : $" {skipped} couldn't be read, so they were skipped.");
            }
            else
            {
                text.Append(outcome.Skipped == 1 ? " 1 was skipped." : $" {skipped} were skipped.");
            }
        }

        if (outcome.Problem is { } problem)
        {
            text.Append(' ').Append(ProblemText(problem));
        }

        return text.ToString();
    }

    private static string KindOfSound(string format) => format switch
    {
        "wav" => "WAV sound",
        "mp3" => "MP3 sound",
        "ogg" => "OGG sound",
        _ => "Sound",
    };

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.InvariantCulture) + text[1..];

    private static string Plural(long count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count.ToString(CultureInfo.InvariantCulture)} {noun}s";
}
