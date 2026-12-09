using System.Globalization;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Presentation.CloudLibrary;
using static StreamStudio.Core.Tests.Presentation.CloudLibrary.CloudFilesSample;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>The Cloud files list: which folder a file is in, how it is tagged and dated, how the list is searched and sorted, and what "Clear videos" would remove.</summary>
public sealed class CloudFilesPresenterTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 15, 15, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-8), "Test", "Test");
    private static readonly IReadOnlySet<string> NoneHere = new HashSet<string>();

    private static CloudFileRow RowOf(CloudAsset asset, bool onThisPc = false) =>
        CloudFilesPresenter.Row(asset, onThisPc, Now, TimeZoneInfo.Utc, Invariant);

    private static IReadOnlyList<CloudFileRow> RowsOf(params CloudAsset[] assets) =>
        CloudFilesPresenter.Rows(assets, NoneHere, Now, TimeZoneInfo.Utc, Invariant);

    private static void AssertIds(string[] expected, IEnumerable<CloudFileRow> rows) =>
        Assert.Equal(expected, rows.Select(row => row.AssetId).ToArray());

    private static void AssertRemoves(string[] expected, CloudClearPlan plan) =>
        Assert.Equal(expected, plan.Assets.Select(asset => asset.AssetId).ToArray());

    private static CloudSyncStatus Sync(bool busy = true, string? current = null, long sent = 0, long total = 0, bool preparing = false) =>
        new(busy, current, sent, total, 0, 0, 0, null, preparing);

    // A cloned culture with its own month names and a 12-hour clock, so a test can tell the culture it was given from the PC's.
    private static CultureInfo Shouting()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        string[] months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC", ""];
        culture.DateTimeFormat.AbbreviatedMonthNames = months;
        culture.DateTimeFormat.AbbreviatedMonthGenitiveNames = months;
        culture.DateTimeFormat.ShortTimePattern = "h:mm tt";
        culture.DateTimeFormat.AMDesignator = "am";
        culture.DateTimeFormat.PMDesignator = "pm";
        return culture;
    }

    // One of each kind of file, newest first: a, b, c, d, e, f. The sound has a hex name, as sounds from the media library do.
    private static IReadOnlyList<CloudFileRow> Library() => RowsOf(
        Asset("a", "Boss fight.mp4", CloudAssetRole.Recording, bytes: 900, at: Now.AddDays(-1)),
        Asset("b", "Final clip.mp4", CloudAssetRole.Clip, bytes: 300, at: Now.AddDays(-2)),
        Asset("c", "Stream recap.mp4", CloudAssetRole.Export, bytes: 500, at: Now.AddDays(-3)),
        Asset("d", "0123abcd", CloudAssetRole.Sound, bytes: 100, at: Now.AddDays(-4)),
        Asset("e", "Logo.png", CloudAssetRole.Artwork, bytes: 50, at: Now.AddDays(-5)),
        Asset("f", "Old stream.webm", CloudAssetRole.Recording, kind: CloudAssetKind.Video, mime: "video/webm", bytes: 700, at: Now.AddDays(-6)));

    // Two files tie on date, two on name, and two on size, so every sort has a tie to break.
    private static IReadOnlyList<CloudFileRow> Ties() => RowsOf(
        Asset("a", "banana.mp4", bytes: 300, at: Now.AddDays(-1)),
        Asset("b", "Apple.mp4", bytes: 300, at: Now.AddDays(-1)),
        Asset("c", "apple.mp4", bytes: 900, at: Now.AddDays(-2)),
        Asset("d", "Cherry.mp4", bytes: 100, at: Now.AddDays(-3)));

    // In this order: on this PC, only in the library, still sending, an export only in the library, a sound, and an animation used as artwork.
    private static List<CloudFileRow> PlanRows() =>
    [
        RowOf(Asset("A", "A.mp4", CloudAssetRole.Recording, bytes: 100), onThisPc: true),
        RowOf(Asset("B", "B.mp4", CloudAssetRole.Recording, bytes: 200)),
        RowOf(Asset("C", "C.mp4", CloudAssetRole.Clip, bytes: 400, state: CloudAssetState.Pending)),
        RowOf(Asset("D", "D.mp4", CloudAssetRole.Export, bytes: 800)),
        RowOf(Asset("E", "E.mp3", CloudAssetRole.Sound, bytes: 1600)),
        RowOf(Asset("F", "F.mp4", CloudAssetRole.Artwork, kind: CloudAssetKind.Video, bytes: 3200)),
    ];

    // Folders

    [Fact]
    public void ReelForge_files_are_visible_but_never_included_in_a_cleanup_plan()
    {
        var video = Asset("rf-video", "Clip.webm", CloudAssetRole.Reel) with { ReadOnly = true };
        var managed = Asset("rf-managed", "New reel.mp4", CloudAssetRole.Reel);
        var project = Asset("rf-project", "Project.rf", CloudAssetRole.File, kind: CloudAssetKind.File,
            mime: "application/octet-stream") with { ReadOnly = true };
        var rows = RowsOf(video, project, managed);

        Assert.Equal(3, CloudFilesPresenter.Visible(rows, CloudFolder.All, "", CloudSort.Name).Count);
        Assert.Equal(2, CloudFilesPresenter.Visible(rows, CloudFolder.Videos, "", CloudSort.Name).Count);
        AssertIds(["rf-video", "rf-managed"], CloudFilesPresenter.Visible(rows, CloudFolder.Reels, "", CloudSort.Name));
        Assert.Equal(2, CloudFilesPresenter.Count(rows, CloudFolder.Reels));
        Assert.Empty(CloudFilesPresenter.Visible(rows, CloudFolder.Exports, "", CloudSort.Name));
        Assert.Single(CloudFilesPresenter.Visible(rows, CloudFolder.Other, "", CloudSort.Name));
        Assert.Single(CloudFilesPresenter.Visible(rows, CloudFolder.All, "Project", CloudSort.Name));
        Assert.All(rows, row => Assert.Equal(CloudFilesWords.ReelForgeFile, CloudFilesPresenter.Status(row)));
        Assert.Empty(CloudFilesPresenter.Plan(rows, includeOnlyInLibrary: true).Assets);
        Assert.Equal(CloudFilesWords.Sending,
            CloudFilesPresenter.Status(RowOf(managed with { State = CloudAssetState.Pending })));
    }

    [Theory]
    [InlineData(CloudFolder.All, false, false)]
    [InlineData(CloudFolder.Videos, false, true)]
    [InlineData(CloudFolder.Recordings, true, true)]
    [InlineData(CloudFolder.Clips, true, true)]
    [InlineData(CloudFolder.Exports, true, true)]
    [InlineData(CloudFolder.Reels, true, false)]
    [InlineData(CloudFolder.Sounds, false, false)]
    [InlineData(CloudFolder.Artwork, false, false)]
    public void Only_the_video_folders_offer_resync_and_clear(CloudFolder folder, bool subfolder, bool videoFolder)
    {
        Assert.Equal(subfolder, CloudFilesPresenter.IsSubfolder(folder));
        Assert.Equal(videoFolder, CloudFilesPresenter.IsVideoFolder(folder));
    }

    [Fact]
    public void The_tree_shows_every_folder_once_with_All_files_first()
    {
        Assert.Equal(CloudFolder.All, CloudFilesPresenter.Tree[0]);
        Assert.Equal(Enum.GetValues<CloudFolder>().Order().ToArray(), CloudFilesPresenter.Tree.Order().ToArray());
        Assert.Equal(CloudFilesPresenter.Tree.Count, CloudFilesPresenter.Tree.Distinct().Count());
        Assert.All(CloudFilesPresenter.Tree, folder => Assert.NotEqual("Files", CloudFilesWords.FolderName(folder)));
    }

    [Theory]
    [InlineData(CloudAssetRole.Recording, "All,Videos,Recordings")]
    [InlineData(CloudAssetRole.Clip, "All,Videos,Clips")]
    [InlineData(CloudAssetRole.Export, "All,Videos,Exports")]
    [InlineData(CloudAssetRole.Reel, "All,Videos,Reels")]
    [InlineData(CloudAssetRole.Sound, "All,Sounds")]
    [InlineData(CloudAssetRole.Artwork, "All,Artwork")]
    public void A_file_is_in_All_files_and_in_the_folders_of_its_own_kind(CloudAssetRole role, string folders)
    {
        var asset = Asset("a", role: role);

        var inside = CloudFilesPresenter.Tree.Where(folder => CloudFilesPresenter.InFolder(asset, folder));

        Assert.Equal(folders, string.Join(",", inside));
    }

    [Fact]
    public void Every_kind_of_file_the_library_keeps_has_a_folder_of_its_own()
    {
        var folders = CloudFilesPresenter.Tree.Where(folder => folder != CloudFolder.All).ToArray();

        Assert.All(Enum.GetValues<CloudAssetRole>(), role =>
            Assert.Contains(folders, folder => CloudFilesPresenter.InFolder(Asset("a", role: role), folder)));
    }

    [Fact]
    public void An_animation_used_as_artwork_is_artwork_and_not_a_video()
    {
        var animation = Asset("a", "Loop.mp4", CloudAssetRole.Artwork, kind: CloudAssetKind.Video);

        Assert.False(CloudFilesPresenter.IsVideo(animation));
        Assert.False(CloudFilesPresenter.InFolder(animation, CloudFolder.Videos));
        Assert.True(CloudFilesPresenter.InFolder(animation, CloudFolder.Artwork));
    }

    [Fact]
    public void A_folder_that_does_not_exist_holds_nothing()
    {
        Assert.False(CloudFilesPresenter.InFolder(Asset("a"), (CloudFolder)99));
    }

    // Type tags

    [Theory]
    [InlineData("Take 1.mp4", CloudFileFormats.Mp4, "MP4")]
    [InlineData("Theme.mp3", CloudFileFormats.Mp3, "MP3")]
    [InlineData("Logo.png", CloudFileFormats.Png, "PNG")]
    [InlineData("Photo.jpg", CloudFileFormats.Jpeg, "JPG")]
    [InlineData("Photo.jpeg", CloudFileFormats.Jpeg, "JPEG")]
    [InlineData("Photo.JPEG", CloudFileFormats.Jpeg, "JPEG")]
    [InlineData("Photo", CloudFileFormats.Jpeg, "JPG")]
    [InlineData("Party.gif", CloudFileFormats.Gif, "GIF")]
    [InlineData("0123456789abcdef0123456789abcdef", CloudFileFormats.Mp3, "MP3")]
    [InlineData("Take 1.webm", CloudFileFormats.Mp4, "MP4")]
    public void A_file_the_library_keeps_is_tagged_by_its_type_whatever_its_name_ends_with(string name, string mime, string expected)
    {
        var asset = Asset("a", name, mime: mime);

        Assert.Equal(expected, CloudFilesPresenter.TypeTag(asset));
    }

    [Theory]
    [InlineData("Intro.webm", "video/webm", CloudAssetKind.Video, "WEBM")]
    [InlineData("Fight.mkv", "video/x-matroska", CloudAssetKind.Video, "MKV")]
    [InlineData("clip.MOV", "video/quicktime", CloudAssetKind.Video, "MOV")]
    [InlineData("Hit.wav", "audio/wav", CloudAssetKind.Audio, "WAV")]
    [InlineData("Pic.webp", "image/webp", CloudAssetKind.Image, "WEBP")]
    [InlineData("Old.b7", "application/octet-stream", CloudAssetKind.Video, "B7")]
    [InlineData("Old.abcde", "application/octet-stream", CloudAssetKind.Video, "ABCDE")]
    public void A_file_sent_before_the_library_kept_to_those_types_shows_its_own_ending(string name, string mime, CloudAssetKind kind, string expected)
    {
        var asset = Asset("a", name, kind: kind, mime: mime);

        Assert.Equal(expected, CloudFilesPresenter.TypeTag(asset));
    }

    [Theory]
    [InlineData("Take", CloudAssetKind.Video, "Video")]
    [InlineData("Take.", CloudAssetKind.Video, "Video")]
    [InlineData("Hit", CloudAssetKind.Audio, "Audio")]
    [InlineData("Pic", CloudAssetKind.Image, "Image")]
    [InlineData("Pic.x", CloudAssetKind.Image, "Image")]
    [InlineData("Pic.abcdef", CloudAssetKind.Image, "Image")]
    [InlineData("Pic.mp 4", CloudAssetKind.Video, "Video")]
    [InlineData("Pic.caf\u00E9", CloudAssetKind.Image, "Image")]
    public void A_file_with_no_usable_ending_is_tagged_by_what_kind_of_file_it_is(string name, CloudAssetKind kind, string expected)
    {
        var asset = Asset("a", name, kind: kind, mime: "application/octet-stream");

        Assert.Equal(expected, CloudFilesPresenter.TypeTag(asset));
    }

    [Fact]
    public void A_kind_of_file_the_page_does_not_know_is_just_a_file()
    {
        var asset = Asset("a", "Mystery", kind: (CloudAssetKind)99, mime: "application/octet-stream");

        Assert.Equal("File", CloudFilesPresenter.TypeTag(asset));
    }

    // Days and times

    [Theory]
    [InlineData("2026-10-24T00:00:00Z", "Today")]
    [InlineData("2026-10-24T15:14:00Z", "Today")]
    [InlineData("2026-10-23T23:59:00Z", "Yesterday")]
    [InlineData("2026-10-23T00:00:00Z", "Yesterday")]
    [InlineData("2026-10-22T12:00:00Z", "Oct 22")]
    [InlineData("2026-01-02T09:00:00Z", "Jan 2")]
    [InlineData("2025-12-31T23:00:00Z", "Dec 31, 2025")]
    [InlineData("2026-10-25T09:00:00Z", "Oct 25")]
    [InlineData("2027-01-05T09:00:00Z", "Jan 5, 2027")]
    public void A_day_is_said_as_today_yesterday_or_the_date(string added, string expected) =>
        Assert.Equal(expected, CloudFilesPresenter.When(DateTimeOffset.Parse(added, Invariant), Now, TimeZoneInfo.Utc, Invariant));

    [Fact]
    public void The_day_is_worked_out_in_the_persons_own_time_zone()
    {
        var justAfterMidnightInUtc = new DateTimeOffset(2026, 10, 24, 1, 0, 0, TimeSpan.Zero);
        var firstMorningOfTheYearInUtc = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);

        Assert.Equal("Today", CloudFilesPresenter.When(justAfterMidnightInUtc, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Yesterday", CloudFilesPresenter.When(justAfterMidnightInUtc, Now, Pacific, Invariant));
        Assert.Equal("Jan 1", CloudFilesPresenter.When(firstMorningOfTheYearInUtc, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Dec 31, 2025", CloudFilesPresenter.When(firstMorningOfTheYearInUtc, Now, Pacific, Invariant));
    }

    [Fact]
    public void Whether_the_year_is_shown_depends_on_the_persons_own_new_year()
    {
        var earlyNewYearInUtc = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        var lastWeekOfTheYear = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var theDayBefore = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal("Dec 28, 2026", CloudFilesPresenter.When(lastWeekOfTheYear, earlyNewYearInUtc, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Dec 28", CloudFilesPresenter.When(lastWeekOfTheYear, earlyNewYearInUtc, Pacific, Invariant));
        Assert.Equal("Dec 30, 2026", CloudFilesPresenter.When(theDayBefore, earlyNewYearInUtc, TimeZoneInfo.Utc, Invariant));
        Assert.Equal("Yesterday", CloudFilesPresenter.When(theDayBefore, earlyNewYearInUtc, Pacific, Invariant));
    }

    [Fact]
    public void The_date_and_the_clock_follow_the_culture_they_are_given()
    {
        var culture = Shouting();

        Assert.Equal("OCT 22", CloudFilesPresenter.When(new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero), Now, TimeZoneInfo.Utc, culture));
        Assert.Equal("Today", CloudFilesPresenter.When(Now, Now, TimeZoneInfo.Utc, culture));
        Assert.Equal("3:15 pm", CloudFilesPresenter.Clock(Now, TimeZoneInfo.Utc, culture));
        Assert.Equal("15:15", CloudFilesPresenter.Clock(Now, TimeZoneInfo.Utc, Invariant));
    }

    [Fact]
    public void The_clock_is_read_in_the_persons_own_time_zone()
    {
        Assert.Equal("07:15", CloudFilesPresenter.Clock(Now, Pacific, Invariant));
        Assert.Equal("7:15 am", CloudFilesPresenter.Clock(Now, Pacific, Shouting()));
    }

    // Rows

    [Fact]
    public void A_row_has_its_words_worked_out()
    {
        var asset = Asset("x", "Boss fight.mp4", bytes: 5 * 1024 * 1024, at: Now.AddDays(-1));

        var row = CloudFilesPresenter.Row(asset, true, Now, TimeZoneInfo.Utc, Invariant);

        Assert.Equal("x", row.AssetId);
        Assert.Equal("Boss fight.mp4", row.Name);
        Assert.Equal("MP4", row.TypeTag);
        Assert.Equal("5.0 MB", row.SizeText);
        Assert.Equal("Yesterday", row.AddedText);
        Assert.True(row.OnThisPc);
    }

    [Theory]
    [InlineData(CloudAssetState.Committed, true, true, false, "On this PC too")]
    [InlineData(CloudAssetState.Committed, false, true, true, "Only in your library")]
    [InlineData(CloudAssetState.Pending, true, false, false, "Sending…")]
    [InlineData(CloudAssetState.Pending, false, false, false, "Sending…")]
    public void A_file_is_only_in_the_library_when_it_is_finished_and_this_PC_does_not_have_it(CloudAssetState state, bool onThisPc, bool ready, bool onlyInLibrary, string status)
    {
        var row = RowOf(Asset("a", state: state), onThisPc);

        Assert.Equal(ready, row.Ready);
        Assert.Equal(onlyInLibrary, row.OnlyInLibrary);
        Assert.Equal(status, CloudFilesPresenter.Status(row));
    }

    [Fact]
    public void The_newest_file_comes_first_and_ties_go_by_name_then_id()
    {
        var assets = new[]
        {
            Asset("1", "Old.mp4", at: Noon.AddDays(-3)),
            Asset("2", "beta.mp4", at: Noon),
            Asset("3", "Alpha.mp4", at: Noon),
            Asset("5", "same.mp4", at: Noon.AddHours(-1)),
            Asset("4", "SAME.mp4", at: Noon.AddHours(-1)),
        };

        AssertIds(["3", "2", "4", "5", "1"], CloudFilesPresenter.Rows(assets, NoneHere, Now, TimeZoneInfo.Utc, Invariant));
    }

    [Fact]
    public void The_rows_never_depend_on_the_order_the_library_listed_the_files_in()
    {
        var assets = new[]
        {
            Asset("1", "a.mp4", at: Noon.AddHours(-1)),
            Asset("2", "b.mp4", at: Noon),
            Asset("3", "c.mp4", at: Noon.AddHours(-2)),
            Asset("4", "d.mp4", at: Noon),
        };

        var forwards = CloudFilesPresenter.Rows(assets, NoneHere, Now, TimeZoneInfo.Utc, Invariant);
        var backwards = CloudFilesPresenter.Rows(assets.Reverse(), NoneHere, Now, TimeZoneInfo.Utc, Invariant);
        var shuffled = CloudFilesPresenter.Rows([assets[2], assets[0], assets[3], assets[1]], NoneHere, Now, TimeZoneInfo.Utc, Invariant);

        AssertIds(["2", "4", "1", "3"], forwards);
        Assert.Equal(forwards, backwards);
        Assert.Equal(forwards, shuffled);
    }

    [Fact]
    public void Two_reads_of_an_unchanged_library_give_equal_rows()
    {
        var assets = new[] { Asset("1", "a.mp4"), Asset("2", "b.mp4", at: Noon.AddHours(-1)) };
        var here = new HashSet<string> { "2" };

        var first = CloudFilesPresenter.Rows(assets, here, Now, TimeZoneInfo.Utc, Invariant);
        var second = CloudFilesPresenter.Rows([.. assets], here, Now.AddMinutes(1), TimeZoneInfo.Utc, Invariant);

        Assert.True(first.SequenceEqual(second));
    }

    [Fact]
    public void Each_row_says_whether_this_PC_has_the_file()
    {
        var assets = new[] { Asset("1", "a.mp4", at: Noon), Asset("2", "b.mp4", at: Noon.AddHours(-1)), Asset("3", "c.mp4", at: Noon.AddHours(-2)) };

        var rows = CloudFilesPresenter.Rows(assets, new HashSet<string> { "2", "not-in-the-library" }, Now, TimeZoneInfo.Utc, Invariant);

        Assert.Equal(new[] { false, true, false }, rows.Select(row => row.OnThisPc).ToArray());
    }

    // Folders, search and sort

    [Theory]
    [InlineData(CloudFolder.All, "a,b,c,d,e,f")]
    [InlineData(CloudFolder.Videos, "a,b,c,f")]
    [InlineData(CloudFolder.Recordings, "a,f")]
    [InlineData(CloudFolder.Clips, "b")]
    [InlineData(CloudFolder.Exports, "c")]
    [InlineData(CloudFolder.Sounds, "d")]
    [InlineData(CloudFolder.Artwork, "e")]
    public void A_folder_shows_only_its_own_files(CloudFolder folder, string expected) =>
        Assert.Equal(expected, string.Join(",", CloudFilesPresenter.Visible(Library(), folder, null, CloudSort.Newest).Select(row => row.AssetId)));

    [Theory]
    [InlineData(CloudFolder.All, 6)]
    [InlineData(CloudFolder.Videos, 4)]
    [InlineData(CloudFolder.Recordings, 2)]
    [InlineData(CloudFolder.Clips, 1)]
    [InlineData(CloudFolder.Exports, 1)]
    [InlineData(CloudFolder.Sounds, 1)]
    [InlineData(CloudFolder.Artwork, 1)]
    public void A_folder_counts_its_own_files(CloudFolder folder, int expected)
    {
        Assert.Equal(expected, CloudFilesPresenter.Count(Library(), folder));
        Assert.Equal(0, CloudFilesPresenter.Count([], folder));
    }

    [Theory]
    [InlineData("boss", "a")]
    [InlineData("BOSS FIGHT", "a")]
    [InlineData("  boss  ", "a")]
    [InlineData("mp3", "d")]
    [InlineData("Png", "e")]
    [InlineData("webm", "f")]
    [InlineData("stream", "c,f")]
    [InlineData("STREAM", "c,f")]
    [InlineData("mp4", "a,b,c")]
    [InlineData("zzz", "")]
    [InlineData("", "a,b,c,d,e,f")]
    [InlineData("   ", "a,b,c,d,e,f")]
    [InlineData(null, "a,b,c,d,e,f")]
    public void The_search_matches_the_name_or_the_type_in_any_case_and_ignores_stray_spaces(string? search, string expected) =>
        Assert.Equal(expected, string.Join(",", CloudFilesPresenter.Visible(Library(), CloudFolder.All, search, CloudSort.Newest).Select(row => row.AssetId)));

    [Theory]
    [InlineData(CloudFolder.Sounds, "boss", "")]
    [InlineData(CloudFolder.Videos, "stream", "c,f")]
    [InlineData(CloudFolder.Recordings, "stream", "f")]
    [InlineData(CloudFolder.Artwork, "mp3", "")]
    public void The_search_only_looks_inside_the_open_folder(CloudFolder folder, string search, string expected) =>
        Assert.Equal(expected, string.Join(",", CloudFilesPresenter.Visible(Library(), folder, search, CloudSort.Newest).Select(row => row.AssetId)));

    [Theory]
    [InlineData(CloudSort.Newest, "b,a,c,d")]
    [InlineData(CloudSort.Oldest, "d,c,b,a")]
    [InlineData(CloudSort.Name, "b,c,a,d")]
    [InlineData(CloudSort.Largest, "c,b,a,d")]
    public void Every_sort_breaks_ties_the_same_way_whatever_order_the_rows_arrive_in(CloudSort sort, string expected)
    {
        var rows = Ties();

        Assert.Equal(expected, string.Join(",", CloudFilesPresenter.Visible(rows, CloudFolder.All, null, sort).Select(row => row.AssetId)));
        Assert.Equal(expected, string.Join(",", CloudFilesPresenter.Visible([.. rows.Reverse()], CloudFolder.All, null, sort).Select(row => row.AssetId)));
    }

    [Theory]
    [InlineData(CloudSort.Newest)]
    [InlineData(CloudSort.Oldest)]
    [InlineData(CloudSort.Name)]
    [InlineData(CloudSort.Largest)]
    public void Files_that_match_in_everything_but_their_id_are_put_in_id_order(CloudSort sort)
    {
        var rows = RowsOf(Asset("2", "Same.mp4", bytes: 10), Asset("1", "same.mp4", bytes: 10));

        AssertIds(["1", "2"], CloudFilesPresenter.Visible(rows, CloudFolder.All, null, sort));
    }

    // What is running

    [Fact]
    public void While_nothing_is_named_the_work_is_just_working()
    {
        Assert.Equal(CloudFilesWords.Working, CloudFilesPresenter.Work(CloudSyncStatus.Idle));
        Assert.Equal(CloudFilesWords.Working, CloudFilesPresenter.Work(Sync(current: null)));
        Assert.Equal(CloudFilesWords.Working, CloudFilesPresenter.Work(Sync(busy: false, current: @"C:\Recordings\Take 1.mp4")));
    }

    [Fact]
    public void The_work_names_the_file_without_its_folder()
    {
        Assert.Equal("Working on Take 1.mp4", CloudFilesPresenter.Work(Sync(current: @"C:\Recordings\Take 1.mp4")));
        Assert.Equal("Working on Take 1.mp4", CloudFilesPresenter.Work(Sync(current: "Take 1.mp4")));
        Assert.Equal("Getting Take 1.mp4 ready…", CloudFilesPresenter.Work(Sync(current: @"C:\Recordings\Take 1.mp4", preparing: true)));
    }

    [Theory]
    [InlineData(0L, 0L, 0)]
    [InlineData(50L, 0L, 0)]
    [InlineData(0L, 100L, 0)]
    [InlineData(50L, 100L, 50)]
    [InlineData(1L, 3L, 33)]
    [InlineData(100L, 100L, 100)]
    [InlineData(200L, 100L, 100)]
    [InlineData(-5L, 100L, 0)]
    [InlineData(50L, -100L, 0)]
    public void The_progress_bar_stays_between_nothing_and_everything(long sent, long total, int expected) =>
        Assert.Equal(expected, CloudFilesPresenter.Percent(Sync(sent: sent, total: total)));

    // What "Clear videos" removes

    [Fact]
    public void Clearing_removes_the_videos_on_this_PC_and_the_ones_still_sending_but_leaves_the_ones_only_in_the_library()
    {
        var plan = CloudFilesPresenter.Plan(PlanRows(), includeOnlyInLibrary: false);

        AssertRemoves(["A", "C"], plan);
        Assert.Equal(2, plan.Count);
        Assert.Equal(100 + 400, plan.Bytes);
        Assert.Equal(2, plan.OnlyInLibraryCount);
        Assert.Equal(200 + 800, plan.OnlyInLibraryBytes);
        Assert.False(plan.IncludesOnlyInLibrary);
    }

    [Fact]
    public void Clearing_removes_the_videos_only_in_the_library_too_when_she_chooses_that()
    {
        var plan = CloudFilesPresenter.Plan(PlanRows(), includeOnlyInLibrary: true);

        AssertRemoves(["A", "B", "C", "D"], plan);
        Assert.Equal(4, plan.Count);
        Assert.Equal(100 + 200 + 400 + 800, plan.Bytes);
        Assert.Equal(2, plan.OnlyInLibraryCount);
        Assert.Equal(200 + 800, plan.OnlyInLibraryBytes);
        Assert.True(plan.IncludesOnlyInLibrary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clearing_never_touches_sounds_or_artwork_even_when_only_the_library_has_them(bool includeOnlyInLibrary)
    {
        var rows = PlanRows().Where(row => row.AssetId is "E" or "F").ToList();

        var plan = CloudFilesPresenter.Plan(rows, includeOnlyInLibrary);

        Assert.Empty(plan.Assets);
        Assert.Equal(0, plan.Bytes);
        Assert.Equal(0, plan.OnlyInLibraryCount);
        Assert.Equal(0, plan.OnlyInLibraryBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clearing_an_empty_library_removes_nothing(bool includeOnlyInLibrary)
    {
        var plan = CloudFilesPresenter.Plan([], includeOnlyInLibrary);

        Assert.Equal(0, plan.Count);
        Assert.Equal(0, plan.Bytes);
        Assert.Equal(0, plan.OnlyInLibraryCount);
        Assert.Equal(includeOnlyInLibrary, plan.IncludesOnlyInLibrary);
    }

    [Fact]
    public void The_plan_keeps_the_order_of_the_rows_it_was_given()
    {
        var reversed = PlanRows().AsEnumerable().Reverse().ToList();

        AssertRemoves(["D", "C", "B", "A"], CloudFilesPresenter.Plan(reversed, true));
        AssertRemoves(["C", "A"], CloudFilesPresenter.Plan(reversed, false));
    }

    [Fact]
    public void A_plan_made_from_the_rows_a_listing_gave_removes_the_same_files()
    {
        var rows = CloudFilesPresenter.Rows(
            [
                Asset("1", "a.mp4", CloudAssetRole.Recording, at: Noon),
                Asset("2", "b.mp4", CloudAssetRole.Clip, at: Noon.AddHours(-1)),
                Asset("3", "c.mp3", CloudAssetRole.Sound, at: Noon.AddHours(-2)),
            ],
            new HashSet<string> { "1" },
            Now,
            TimeZoneInfo.Utc,
            Invariant);

        var plan = CloudFilesPresenter.Plan(rows, includeOnlyInLibrary: false);

        AssertRemoves(["1"], plan);
        Assert.Equal(1, plan.OnlyInLibraryCount);
    }

    // Nothing is refused quietly

    [Fact]
    public void Working_out_the_page_from_nothing_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Row(null!, false, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Row(Asset("a"), false, Now, null!, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Row(Asset("a"), false, Now, TimeZoneInfo.Utc, null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Rows(null!, NoneHere, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Rows([], null!, Now, TimeZoneInfo.Utc, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.When(Now, Now, null!, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.When(Now, Now, TimeZoneInfo.Utc, null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Clock(Now, null!, Invariant));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Clock(Now, TimeZoneInfo.Utc, null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Visible(null!, CloudFolder.All, null, CloudSort.Newest));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Count(null!, CloudFolder.All));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Status(null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Work(null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Percent(null!));
        Assert.Throws<ArgumentNullException>(() => CloudFilesPresenter.Plan(null!, false));
    }
}
