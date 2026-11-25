using StreamStudio.Core.Presentation;

namespace StreamStudio.Core.Tests.Presentation;

public sealed class InOrderProgressTests
{
    [Fact]
    public async Task Reports_are_applied_at_once_on_the_calling_thread_in_order()
    {
        var seen = new List<int>();
        var progress = new InOrderProgress<int>(seen.Add);

        await Task.Run(() => { for (var i = 0; i < 100; i++) progress.Report(i); }, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(0, 100), seen);
    }
}
