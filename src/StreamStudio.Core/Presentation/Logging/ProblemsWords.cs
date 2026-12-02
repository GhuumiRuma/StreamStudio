using System.Globalization;

namespace StreamStudio.Core.Presentation.Logging;

/// <summary>Plain words for "Problems and logs" in Settings and for the notice after Stream Studio closed unexpectedly.</summary>
public static class ProblemsWords
{
    public const string Title = "Problems and logs";

    public const string Intro =
        "If something goes wrong, Stream Studio saves a short note about it on this PC. Nothing is ever sent anywhere. You choose whether to share a note with someone who is helping you.";

    public const string KeepReportsLabel = "Save a note when something stops unexpectedly";

    public const string KeepDaysLabel = "Keep notes and logs for";

    public const string DetailedLabel = "Write extra detail in the logs";
    public const string DetailedHint = "Helps when someone is working out a problem with you. Logs get bigger and the video engine picks it up the next time it starts.";
    public const string NoReports = "No notes saved. That's good news.";

    public const string OpenReportsFolder = "Open notes folder";

    public const string DeleteReports = "Delete all notes";

    public const string CopyDiagnostics = "Copy help info";

    public const string OpenLogFolder = "Open log folder";

    public const string CopiedHelpInfo = "Copied — keys are hidden.";

    public const string SaveReport = "Save a problem report";
    public const string SavedReport = "Saved. It only goes where you saved it; nothing is sent.";

    public const string ReportFailed = "The problem report couldn't be saved.";

    public const string TryAgain = "Try again";

    public const string SaveReportTitle = "Save a problem report";

    public const string ReportFilter = "Zip file (*.zip)|*.zip";

    public const string SavingReport = "Saving…";
    public static string ReportFileName(DateTimeOffset now) =>
        "Stream Studio problem report " + now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".zip";

    public const string PreviousRunMessage =
        "Stream Studio closed unexpectedly last time. Your settings and scenes are safe.";

    public const string PreviousRunDetails = "See help info";

    public const string PreviousRunDismiss = "Dismiss";

    public const string PreviousRunLabel = "Message about the last time Stream Studio closed";

    public static string KeepDaysChoice(int days) => days.ToString(CultureInfo.InvariantCulture) + " days";

    public static string ReportCount(int count) => count switch
    {
        0 => NoReports,
        1 => "1 note saved on this PC.",
        _ => count.ToString(CultureInfo.InvariantCulture) + " notes saved on this PC.",
    };

    public static string Deleted(int count) => count switch
    {
        0 => "There were no notes to delete.",
        1 => "Deleted 1 note.",
        _ => "Deleted " + count.ToString(CultureInfo.InvariantCulture) + " notes.",
    };
}
