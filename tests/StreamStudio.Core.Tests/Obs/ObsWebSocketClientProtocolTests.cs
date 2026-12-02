using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsWebSocketClientProtocolTests
{
    [Fact]
    public async Task IdentifyUsesConfiguredSubscriptionMaskAndReidentifyChangesIt()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1) })
        {
            EventSubscriptions = ObsEventSubscriptions.Default | ObsEventSubscriptions.InputVolumeMeters,
        };

        await client.ConnectAsync("127.0.0.1", server.Port, null, TestContext.Current.CancellationToken);
        await client.ReidentifyAsync(ObsEventSubscriptions.Default, TestContext.Current.CancellationToken);

        Assert.Equal([ObsEventSubscriptions.Default | ObsEventSubscriptions.InputVolumeMeters, ObsEventSubscriptions.Default], server.Identifies);
    }

    [Fact]
    public async Task RequestBatchReturnsOrderedResultsAndUnknownRequestsFail204()
    {
        await using var server = await FakeObsServer.StartAsync(availableRequests: FakeObsServer.AllRequestTypes.Where(r => r != "GetVideoSettings"));
        await using var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1) });
        await client.ConnectAsync("127.0.0.1", server.Port, null, TestContext.Current.CancellationToken);

        var results = await client.RequestBatchAsync([
            new ObsBatchRequest("GetVersion"),
            new ObsBatchRequest("GetVideoSettings"),
            new ObsBatchRequest("GetStreamStatus")
        ], cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(results[0].Success);
        Assert.False(results[1].Success);
        Assert.Equal(ObsRequestException.UnknownRequestType, results[1].Code);
        Assert.True(results[2].Success);
    }

    [Fact]
    public async Task EventDispatchHonoursCurrentSubscriptionMask()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1) });
        var seen = new List<string>();
        client.EventReceived += (_, e) => seen.Add(e.EventType);
        await client.ConnectAsync("127.0.0.1", server.Port, null, TestContext.Current.CancellationToken);

        await server.EmitEventAsync("InputVolumeMeters", new JsonObject(), ObsEventSubscriptions.InputVolumeMeters);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(seen);

        await client.ReidentifyAsync(ObsEventSubscriptions.Default | ObsEventSubscriptions.InputVolumeMeters, TestContext.Current.CancellationToken);
        await server.EmitEventAsync("InputVolumeMeters", new JsonObject(), ObsEventSubscriptions.InputVolumeMeters);
        await EventuallyAsync(() => seen.Contains("InputVolumeMeters"));
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(2);
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
