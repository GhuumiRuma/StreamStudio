using StreamStudio.Core.Presentation.Recording;

namespace StreamStudio.Core.Presentation.CloudLibrary;

/// <summary>Every line the Cloud files page says, in plain words. Nothing here names a protocol, a sign-in detail or an address.</summary>
public static class CloudFilesWords
{
    public const string PageName = "Cloud files";

    public const string PageDescription = "See everything your cloud library holds. The list keeps itself up to date while this page is open.";

    public const string UpToDate = "Up to date";

    public const string NotUpToDate = "Not up to date";

    public const string Refresh = "Refresh";

    public const string Refreshing = "Checking…";

    public const string OpenLibrary = "Open Cloud library";

    public const string NotSetUpTitle = "Your cloud library isn't set up yet";

    public const string NotSetUpBody = "Set it up first. Then everything it holds shows up here.";

    public const string SetUp = "Set up your cloud library";

    public const string SignedOutTitle = "Sign in to see your files";

    public const string SignedOutBody = "Sign in so Stream Studio can look inside your library. A Microsoft sign-in window opens in your browser.";

    public const string SignIn = "Sign in with Microsoft";

    public const string SigningIn = "Waiting for sign-in…";

    public const string SignInDidNotFinish = "The sign-in didn't finish. Try again.";

    public const string Loading = "Looking in your library…";

    public const string UnavailableTitle = "Your files couldn't be loaded";

    public const string CouldNotReach = "Your library can't be reached right now.";

    public const string TryAgain = "Try again";

    public const string EmptyLibraryTitle = "Your library is empty";

    public const string EmptyLibraryBody = "Nothing has been sent yet. Resync videos sends the recordings and clips on this PC. Everything else is sent from the Cloud library page.";

    public const string EmptyVideos = "There are no videos in your library. Choose Resync videos to send the recordings and clips on this PC.";

    public const string FoldersLabel = "Folders";

    public const string SearchLabel = "Search files";

    public const string SearchPlaceholder = "Search by name or type";

    public const string SortLabel = "Sort by";

    public const string ColumnName = "Name";

    public const string ColumnType = "Type";

    public const string ColumnSize = "Size";

    public const string ColumnAdded = "Added";

    public const string ColumnStatus = "Status";

    public const string Sending = "Sending…";

    public const string OnThisPc = "On this PC too";

    public const string OnlyInLibrary = "Only in your library";

    public const string ReelForgeFile = "ReelForge (view only)";

    public const string ReelsHint = "Videos from ReelForge appear here. Open ReelForge to download or manage them. Sending, bringing files back and clearing videos in Stream Studio leave reels alone.";

    public const string AlmostFull = "Your library is almost full.";

    public const string Working = "Working…";

    public const string Stop = "Stop";

    public const string Resync = "Resync videos";

    public const string ResyncHint = "Sends the recordings and clips on this PC that your library is missing.";

    public const string Clear = "Clear videos…";

    public const string ClearHint = "Removes recordings, clips and exports from the library. Reels and files on this PC stay where they are.";

    public const string ClearTitle = "Clear your videos?";

    public const string ClearSafe = "Your recordings and clips on this PC aren't touched, and you can send them again at any time.";

    public const string NothingToRemove = "There are no videos to remove.";

    public const string Remove = "Remove";

    public const string RemoveAndResync = "Remove and resync";

    public const string Cancel = "Cancel";

    public const string DismissLabel = "Dismiss";

    public const string SomethingIsRunning = "Something is already being sent or brought back.";

    public const string DidNotWork = "That didn't work. Try again in a moment.";

    /// <summary>The link on the Cloud library page that opens this page.</summary>
    public const string SeeFiles = "See what's in your library";

    /// <summary>What the Cloud library page says about the kinds of file that go up, and what happens to the ones that aren't already in them.</summary>
    public const string FormatsNote = "Videos are sent as MP4, sounds as MP3, and pictures as PNG, JPG or GIF. Recordings and clips are sent just as they are. Other sounds and pictures are converted on this PC first, and your originals aren't changed. WebM stickers aren't sent and stay on this PC.";

    /// <summary>When the list was last checked successfully, in the person's own time style.</summary>
    public static string Checked(string time) => $"Checked {time}";

    /// <summary>What the page says when it couldn't check the library but still has the last list. The time is the last good check.</summary>
    public static string StaleProblem(string problem, string? time) =>
        time is null ? problem : $"{problem} Showing what was there at {time}.";

    public static string FolderName(CloudFolder folder) => folder switch
    {
        CloudFolder.All => "All files",
        CloudFolder.Videos => "Videos",
        CloudFolder.Recordings => "Recordings",
        CloudFolder.Clips => "Clips",
        CloudFolder.Exports => "Exports",
        CloudFolder.Reels => "Reels",
        CloudFolder.Sounds => "Sounds",
        CloudFolder.Artwork => "Artwork",
        CloudFolder.Other => "Other files",
        _ => "Files",
    };

    public static string SortName(CloudSort sort) => sort switch
    {
        CloudSort.Oldest => "Oldest first",
        CloudSort.Name => "Name (A to Z)",
        CloudSort.Largest => "Largest first",
        _ => "Newest first",
    };

    public static string Files(int count) => count == 1 ? "1 file" : $"{count} files";

    public static string Videos(int count) => count == 1 ? "1 video" : $"{count} videos";

    /// <summary>How many files are on show: "12 files", or "3 of 12 files" while a search narrows the list.</summary>
    public static string Showing(int shown, int total) =>
        shown == total ? Files(total) : $"{shown} of {Files(total)}";

    public static string EmptyFolder(CloudFolder folder) => $"There's nothing in {FolderName(folder)} yet.";

    public static string NoMatches(string search) => $"No files match “{search.Trim()}”.";

    /// <summary>How much of the library is used. The limit is 0 when the library didn't say, and then only the used part shows.</summary>
    public static string Usage(long usedBytes, long limitBytes) => limitBytes > 0
        ? $"{RecordingsPickerPresenter.Size(usedBytes)} of {RecordingsPickerPresenter.Size(limitBytes)} used"
        : $"{RecordingsPickerPresenter.Size(usedBytes)} used";

    public static string WorkingOn(string file) => $"Working on {file}";

    public static string GettingReady(string file) => $"Getting {file} ready…";

    public static string TableCaption(CloudFolder folder, int count) => $"{FolderName(folder)}: {Files(count)}";

    /// <summary>What "Clear videos" is about to remove.</summary>
    public static string ClearPlan(int count, long bytes) => count == 0
        ? "No videos will be removed."
        : $"{Videos(count)} ({RecordingsPickerPresenter.Size(bytes)}) will be removed from your library.";

    /// <summary>The choice to also remove the videos that exist only in the library.</summary>
    public static string CloudOnlyOption(int count, long bytes) => count == 1
        ? $"Also remove 1 video that is only in your library ({RecordingsPickerPresenter.Size(bytes)}). It would be gone for good."
        : $"Also remove {count} videos that are only in your library ({RecordingsPickerPresenter.Size(bytes)}). They would be gone for good.";

    /// <summary>What happens to those videos when the choice is left off.</summary>
    public static string CloudOnlyStays(int count) => count == 1
        ? "1 video that is only in your library will stay."
        : $"{count} videos that are only in your library will stay.";
}
