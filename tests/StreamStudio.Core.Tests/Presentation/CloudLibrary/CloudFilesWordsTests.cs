using System.Reflection;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.Presentation.CloudLibrary;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>The Cloud files page's words: plain, finished and true to what the page does.</summary>
public sealed class CloudFilesWordsTests
{
    private const long Mb = 1024 * 1024;

    private static readonly string[] Jargon = ["error", "exception", "http", "oauth", "token", "scope", "eventsub", "websocket", "subscription", "null", "401", "403", "429", "500"];

    // Every line that has a name or a number in it, said with a few different ones. A new line of this kind must be added here, or the guard below fails.
    private static Dictionary<string, string[]> LinesWithValues() => new()
    {
        [nameof(CloudFilesWords.Checked)] = [CloudFilesWords.Checked("3:15 PM")],
        [nameof(CloudFilesWords.StaleProblem)] =
        [
            CloudFilesWords.StaleProblem(CloudFilesWords.CouldNotReach, null),
            CloudFilesWords.StaleProblem(CloudFilesWords.CouldNotReach, "3:15 PM"),
        ],
        [nameof(CloudFilesWords.FolderName)] = [.. Enum.GetValues<CloudFolder>().Select(CloudFilesWords.FolderName)],
        [nameof(CloudFilesWords.SortName)] = [.. Enum.GetValues<CloudSort>().Select(CloudFilesWords.SortName)],
        [nameof(CloudFilesWords.Files)] = [CloudFilesWords.Files(0), CloudFilesWords.Files(1), CloudFilesWords.Files(12)],
        [nameof(CloudFilesWords.Videos)] = [CloudFilesWords.Videos(0), CloudFilesWords.Videos(1), CloudFilesWords.Videos(12)],
        [nameof(CloudFilesWords.Showing)] = [CloudFilesWords.Showing(12, 12), CloudFilesWords.Showing(3, 12), CloudFilesWords.Showing(0, 1)],
        [nameof(CloudFilesWords.EmptyFolder)] = [.. Enum.GetValues<CloudFolder>().Select(CloudFilesWords.EmptyFolder)],
        [nameof(CloudFilesWords.NoMatches)] = [CloudFilesWords.NoMatches("  boss  ")],
        [nameof(CloudFilesWords.Usage)] = [CloudFilesWords.Usage(5 * Mb, 10 * Mb), CloudFilesWords.Usage(5 * Mb, 0), CloudFilesWords.Usage(3L << 40, 1L << 40)],
        [nameof(CloudFilesWords.WorkingOn)] = [CloudFilesWords.WorkingOn("Take 1.mp4")],
        [nameof(CloudFilesWords.GettingReady)] = [CloudFilesWords.GettingReady("Take 1.mp4")],
        [nameof(CloudFilesWords.TableCaption)] = [.. Enum.GetValues<CloudFolder>().Select(folder => CloudFilesWords.TableCaption(folder, 3))],
        [nameof(CloudFilesWords.ClearPlan)] = [CloudFilesWords.ClearPlan(0, 0), CloudFilesWords.ClearPlan(1, 5 * Mb), CloudFilesWords.ClearPlan(3, 10 * Mb)],
        [nameof(CloudFilesWords.CloudOnlyOption)] = [CloudFilesWords.CloudOnlyOption(1, 5 * Mb), CloudFilesWords.CloudOnlyOption(3, 10 * Mb)],
        [nameof(CloudFilesWords.CloudOnlyStays)] = [CloudFilesWords.CloudOnlyStays(1), CloudFilesWords.CloudOnlyStays(3)],
    };

    private static string[] FixedLines() =>
    [
        .. typeof(CloudFilesWords)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
    ];

    private static string[] EveryLine() => [.. FixedLines(), .. LinesWithValues().Values.SelectMany(lines => lines)];

    [Fact]
    public void Every_line_is_plain_words()
    {
        var lines = EveryLine();

        Assert.Contains(CloudFilesWords.PageName, lines);
        Assert.Contains(CloudFilesWords.FormatsNote, lines);
        Assert.Contains("1 video (5.0 MB) will be removed from your library.", lines);
        Assert.All(lines, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.All(Jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void Every_line_is_finished_text_with_no_address_or_gap_in_it()
    {
        Assert.All(EveryLine(), line =>
        {
            Assert.Equal(line.Trim(), line);
            Assert.DoesNotContain("{", line, StringComparison.Ordinal);
            Assert.DoesNotContain("}", line, StringComparison.Ordinal);
            Assert.DoesNotContain("://", line, StringComparison.Ordinal);
            Assert.DoesNotContain("www.", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("  ", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Every_line_with_a_value_in_it_is_scanned_above()
    {
        var methods = typeof(CloudFilesWords)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .Distinct()
            .Order()
            .ToArray();

        Assert.Equal(LinesWithValues().Keys.Order().ToArray(), methods);
    }

    [Fact]
    public void The_formats_note_names_every_kind_of_file_the_library_keeps()
    {
        string[] kept = [CloudFileFormats.Mp4, CloudFileFormats.Mp3, CloudFileFormats.Png, CloudFileFormats.Jpeg, CloudFileFormats.Gif];

        Assert.All(kept, mime =>
            Assert.Contains(CloudFilesPresenter.TypeTag(CloudFilesSample.Asset("a", "File", mime: mime)), CloudFilesWords.FormatsNote, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, "0 files", "0 videos")]
    [InlineData(1, "1 file", "1 video")]
    [InlineData(2, "2 files", "2 videos")]
    [InlineData(1234, "1234 files", "1234 videos")]
    public void Counts_say_one_or_many(int count, string files, string videos)
    {
        Assert.Equal(files, CloudFilesWords.Files(count));
        Assert.Equal(videos, CloudFilesWords.Videos(count));
    }

    [Theory]
    [InlineData(12, 12, "12 files")]
    [InlineData(1, 1, "1 file")]
    [InlineData(0, 0, "0 files")]
    [InlineData(3, 12, "3 of 12 files")]
    [InlineData(0, 12, "0 of 12 files")]
    [InlineData(1, 2, "1 of 2 files")]
    [InlineData(0, 1, "0 of 1 file")]
    public void The_count_on_show_says_how_many_of_all_the_files_a_search_leaves(int shown, int total, string expected) =>
        Assert.Equal(expected, CloudFilesWords.Showing(shown, total));

    [Theory]
    [InlineData(CloudFolder.All, "All files")]
    [InlineData(CloudFolder.Videos, "Videos")]
    [InlineData(CloudFolder.Recordings, "Recordings")]
    [InlineData(CloudFolder.Clips, "Clips")]
    [InlineData(CloudFolder.Exports, "Exports")]
    [InlineData(CloudFolder.Reels, "Reels")]
    [InlineData(CloudFolder.Sounds, "Sounds")]
    [InlineData(CloudFolder.Artwork, "Artwork")]
    public void Each_folder_has_its_own_name(CloudFolder folder, string expected)
    {
        Assert.Equal(expected, CloudFilesWords.FolderName(folder));
        Assert.Equal($"There's nothing in {expected} yet.", CloudFilesWords.EmptyFolder(folder));
        Assert.Equal($"{expected}: 3 files", CloudFilesWords.TableCaption(folder, 3));
        Assert.Equal($"{expected}: 1 file", CloudFilesWords.TableCaption(folder, 1));
    }

    [Theory]
    [InlineData(CloudSort.Newest, "Newest first")]
    [InlineData(CloudSort.Oldest, "Oldest first")]
    [InlineData(CloudSort.Name, "Name (A to Z)")]
    [InlineData(CloudSort.Largest, "Largest first")]
    public void Each_order_has_its_own_name(CloudSort sort, string expected) =>
        Assert.Equal(expected, CloudFilesWords.SortName(sort));

    [Fact]
    public void A_folder_or_order_the_page_does_not_know_still_gets_a_plain_name()
    {
        Assert.Equal("Files", CloudFilesWords.FolderName((CloudFolder)99));
        Assert.Equal("Newest first", CloudFilesWords.SortName((CloudSort)99));
    }

    [Fact]
    public void A_search_with_no_matches_says_what_was_searched_for_without_the_stray_spaces()
    {
        Assert.Equal("No files match \u201Cboss\u201D.", CloudFilesWords.NoMatches("  boss  "));
        Assert.Equal("No files match \u201Cfinal clip\u201D.", CloudFilesWords.NoMatches("final clip"));
    }

    [Fact]
    public void How_full_the_library_is_says_the_limit_only_when_it_is_known()
    {
        Assert.Equal("5.0 MB of 10.0 MB used", CloudFilesWords.Usage(5 * Mb, 10 * Mb));
        Assert.Equal("5.0 MB used", CloudFilesWords.Usage(5 * Mb, 0));
        Assert.Equal("5.0 MB used", CloudFilesWords.Usage(5 * Mb, -1));
    }

    [Fact]
    public void A_problem_with_the_last_list_still_on_show_says_when_that_list_was_from()
    {
        Assert.Equal("Your library can't be reached right now.", CloudFilesWords.StaleProblem(CloudFilesWords.CouldNotReach, null));
        Assert.Equal(
            "Your library can't be reached right now. Showing what was there at 3:15 PM.",
            CloudFilesWords.StaleProblem(CloudFilesWords.CouldNotReach, "3:15 PM"));
        Assert.Equal("Checked 3:15 PM", CloudFilesWords.Checked("3:15 PM"));
    }

    [Fact]
    public void The_work_names_the_file_it_is_on()
    {
        Assert.Equal("Working on Take 1.mp4", CloudFilesWords.WorkingOn("Take 1.mp4"));
        Assert.Equal("Getting Take 1.mp4 ready\u2026", CloudFilesWords.GettingReady("Take 1.mp4"));
    }

    [Fact]
    public void Clearing_says_how_many_videos_and_how_much_room_they_take()
    {
        Assert.Equal("No videos will be removed.", CloudFilesWords.ClearPlan(0, 0));
        Assert.Equal("1 video (5.0 MB) will be removed from your library.", CloudFilesWords.ClearPlan(1, 5 * Mb));
        Assert.Equal("3 videos (10.0 MB) will be removed from your library.", CloudFilesWords.ClearPlan(3, 10 * Mb));
    }

    [Fact]
    public void Videos_only_in_the_library_are_offered_for_removal_and_say_they_would_be_gone_for_good()
    {
        Assert.Equal(
            "Also remove 1 video that is only in your library (5.0 MB). It would be gone for good.",
            CloudFilesWords.CloudOnlyOption(1, 5 * Mb));
        Assert.Equal(
            "Also remove 3 videos that are only in your library (10.0 MB). They would be gone for good.",
            CloudFilesWords.CloudOnlyOption(3, 10 * Mb));
        Assert.Equal("1 video that is only in your library will stay.", CloudFilesWords.CloudOnlyStays(1));
        Assert.Equal("3 videos that are only in your library will stay.", CloudFilesWords.CloudOnlyStays(3));
    }
}
