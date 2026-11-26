using StreamStudio.Core.Obs;

namespace StreamStudio.Core.History;

/// <summary>Tells a lasting failure (what a change touched is gone) from a passing one (a timeout, a dropped connection, a busy engine).</summary>
public static class UndoFailures
{
    /// <summary>True when the scene, source or item a change refers to isn't there any more, so the change can never apply.</summary>
    public static bool IsGone(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is ObsRequestException { Code: ObsRequestException.ResourceNotFound }) return true;
            if (e is KeyNotFoundException or ObsGoneException) return true;
        }

        return false;
    }

    /// <summary>Runs an engine undo or redo. Only "gone" greys the change; anything else is rethrown so the change stays available.</summary>
    public static async Task RunAsync(Func<Task> work, string goneReason)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsGone(ex))
        {
            throw new HistoryCannotApplyException(goneReason, ex);
        }
        catch (InvalidOperationException ex) when (ex.GetType() == typeof(InvalidOperationException))
        {
            // The service refused in plain words (for example, viewers are seeing that scene).
            throw new HistoryBlockedException(ex.Message, ex);
        }
    }
}
