using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Logging;

/// <summary>
/// The app's structured events. Each has a fixed number, so a line in the log can be found and counted:
/// 1000s starting and stopping, 6000s what she did, 9000s crashes and page script problems.
/// Messages carry kinds, counts and times only: never names, titles, paths, chat or alert text, accounts or addresses.
/// </summary>
public static partial class AppEvents
{
    public const int AppStartedId = 1000;
    public const int AppStoppedId = 1001;
    public const int PreviousRunEndedUnexpectedlyId = 1002;
    public const int UserActionId = 6000;
    public const int UserActionFailedId = 6001;
    public const int UndoId = 6002;
    public const int RedoId = 6003;
    public const int CrashReportSavedId = 9000;
    public const int CrashReportFailedId = 9001;
    public const int PageScriptProblemId = 9002;
    public const int PageProcessFailedId = 9003;

    [LoggerMessage(EventId = AppStartedId, Level = LogLevel.Information, Message = "Stream Studio {Version} started.")]
    public static partial void AppStarted(ILogger logger, string version);

    [LoggerMessage(EventId = AppStoppedId, Level = LogLevel.Information, Message = "Stream Studio stopped after {Minutes} minutes.")]
    public static partial void AppStopped(ILogger logger, long minutes);

    [LoggerMessage(EventId = PreviousRunEndedUnexpectedlyId, Level = LogLevel.Warning, Message = "The last run did not end cleanly.")]
    public static partial void PreviousRunEndedUnexpectedly(ILogger logger);

    [LoggerMessage(EventId = UserActionId, Level = LogLevel.Information, Message = "Action {Action} in {Area} finished in {Milliseconds} ms.")]
    public static partial void UserAction(ILogger logger, string action, string area, long milliseconds);

    [LoggerMessage(EventId = UserActionFailedId, Level = LogLevel.Warning, Message = "Action {Action} in {Area} failed after {Milliseconds} ms.")]
    public static partial void UserActionFailed(ILogger logger, Exception exception, string action, string area, long milliseconds);

    [LoggerMessage(EventId = UndoId, Level = LogLevel.Information, Message = "Undid a change in {Area}.")]
    public static partial void Undone(ILogger logger, string area);

    [LoggerMessage(EventId = RedoId, Level = LogLevel.Information, Message = "Redid a change in {Area}.")]
    public static partial void Redone(ILogger logger, string area);

    [LoggerMessage(EventId = CrashReportSavedId, Level = LogLevel.Information, Message = "A problem report was saved on this PC ({Source}).")]
    public static partial void CrashReportSaved(ILogger logger, string source);

    [LoggerMessage(EventId = CrashReportFailedId, Level = LogLevel.Warning, Message = "A problem report could not be saved.")]
    public static partial void CrashReportFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = PageScriptProblemId, Level = LogLevel.Warning, Message = "A page script problem: {Kind} in {File} at {Line}:{Column}: {Message}")]
    public static partial void PageScriptProblem(ILogger logger, string kind, string file, int line, int column, string message);

    [LoggerMessage(EventId = PageProcessFailedId, Level = LogLevel.Error, Message = "The page's process stopped ({Kind}), so the page was reloaded.")]
    public static partial void PageProcessFailed(ILogger logger, string kind);
}
