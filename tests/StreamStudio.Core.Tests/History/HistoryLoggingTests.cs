using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.History;

/// <summary>Every recorded, undone, redone or refused change leaves a line in the log with its area and outcome, and never its name.</summary>
public sealed class HistoryLoggingTests
{
    [Fact]
    public async Task Recorded_undone_redone_and_refused_changes_are_logged_by_area_and_never_by_name()
    {
        var log = new CaptureLogger<UndoHistory>();
        using var history = new UndoHistory(new FakeTimeProvider(), log, null);
        var allowed = true;
        history.Record(new DelegateEntry("Renamed “Secret Name” to “Other”", "sounds",
            ct => allowed ? Task.CompletedTask : throw new HistoryBlockedException("Not now."),
            ct => Task.CompletedTask));

        await history.UndoAsync(TestContext.Current.CancellationToken);
        await history.RedoAsync(TestContext.Current.CancellationToken);
        allowed = false;
        await history.UndoAsync(TestContext.Current.CancellationToken);

        var text = log.AllText;
        Assert.Contains("Recorded a change in sounds.", text);
        Assert.Contains("Undid a change in sounds.", text);
        Assert.Contains("Redid a change in sounds.", text);
        Assert.Contains("Undo in sounds did not happen: blocked.", text);
        Assert.DoesNotContain("Secret Name", text);
    }
}
