using StreamStudio.Core.History;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.History;

public sealed class UndoFailuresTests
{
    [Fact]
    public async Task A_missing_scene_greys_the_change()
    {
        await Assert.ThrowsAsync<HistoryCannotApplyException>(() => UndoFailures.RunAsync(
            () => throw new ObsException("gone", new ObsRequestException("RemoveScene", ObsRequestException.ResourceNotFound, null)), "Gone."));
    }

    [Fact]
    public async Task A_timeout_or_busy_answer_stays_passing()
    {
        await Assert.ThrowsAsync<TimeoutException>(() => UndoFailures.RunAsync(() => throw new TimeoutException(), "Gone."));
        await Assert.ThrowsAsync<ObsRequestException>(() => UndoFailures.RunAsync(
            () => throw new ObsRequestException("SetSceneItemEnabled", ObsRequestException.InvalidResourceState, null), "Gone."));
    }
}
