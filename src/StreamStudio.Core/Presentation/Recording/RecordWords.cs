using System.Globalization;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Presentation.Recording;

/// <summary>Words and times for recording videos and preparing them for editing.</summary>
public static class RecordWords
{
    /// <summary>A recording clock: "0:07", "12:04" or "1:02:03".</summary>
    public static string Clock(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    public static string Clock(double seconds) => Clock(TimeSpan.FromSeconds(double.IsFinite(seconds) ? seconds : 0));

    public static string Headline(OfflineRecordingStatus status) => status.Phase switch
    {
        StreamRecordingPhase.Starting => "Starting",
        StreamRecordingPhase.Recording when status.Paused => "Paused",
        StreamRecordingPhase.Recording => "Recording",
        StreamRecordingPhase.Finishing => "Saving your video",
        StreamRecordingPhase.Failed => "Recording needs attention",
        _ when status.FilePath is not null => "Video saved",
        _ => "Ready to record",
    };

    public static string Marks(int count) => count switch
    {
        0 => "No marked moments yet",
        1 => "1 marked moment",
        _ => string.Create(CultureInfo.InvariantCulture, $"{count} marked moments"),
    };

    /// <summary>What preparing the video did, for the line under the edit button.</summary>
    public static string PlanResult(CommentaryEditPlan plan, int pieces)
    {
        if (plan.Problem is { } problem) return problem;
        if (plan.Segments is null) return "Nothing needed cutting, so the whole video opened.";
        return plan.RemovedSeconds >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"Cut {Clock(plan.RemovedSeconds)} of pauses. The video opened as {pieces} pieces you can trim or put back.")
            : string.Create(CultureInfo.InvariantCulture, $"The video opened as {pieces} pieces, split at your marks.");
    }

    public static string PauseChoice(double seconds) => seconds switch
    {
        <= 0.5 => "Half a second (snappy)",
        <= 1 => "1 second (natural)",
        _ => string.Create(CultureInfo.InvariantCulture, $"{seconds:0} seconds (relaxed)"),
    };
}
