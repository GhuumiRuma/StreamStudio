using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>
/// OBS on another computer: the connection to it crosses her home network without a secure connection, and OBS's
/// stream settings include her real stream key. So Stream Studio never asks for them there, never copies them, and never
/// sends her old ones back. The fake OBS runs on this PC; the tests tell Stream Studio it's on another computer.
/// </summary>
public sealed class ObsRemoteComputerTests
{
    private const string LanServer = "rtmp://192.168.1.10:1935";
    private const string KeptRequest = "GetStreamServiceSettings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Client_NeverSendsTheRequestForStreamSettings_ToAnotherComputer()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = await ConnectClientAsync(server, onAnotherComputer: true);

        var refused = await Assert.ThrowsAsync<ObsRequestException>(() => client.RequestAsync(KeptRequest, cancellationToken: Ct));
        await client.RequestAsync("GetVersion", cancellationToken: Ct);

        Assert.True(client.IsOnAnotherComputer);
        Assert.Equal(ObsRequestException.NotSentToAnotherComputer, refused.Code);
        Assert.Equal(ObsWebSocketClient.StaysOnThatComputerComment, refused.Comment);
        Assert.Equal(["GetVersion"], server.RequestTypes);
    }

    [Fact]
    public async Task Client_LeavesItOutOfABatch_AndSendsTheRest()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = await ConnectClientAsync(server, onAnotherComputer: true);

        var results = await client.RequestBatchAsync([new("GetVersion"), new(KeptRequest), new("GetStreamStatus")], haltOnFailure: false, Ct);

        Assert.Equal(["GetVersion", KeptRequest, "GetStreamStatus"], results.Select(r => r.RequestType));
        Assert.True(results[0].Success);
        AssertKept(results[1]);
        Assert.True(results[2].Success);
        Assert.Equal(["GetVersion", "GetStreamStatus"], server.RequestTypes);
    }

    [Fact]
    public async Task Client_StopsABatchThatHaltsOnFailure_WhereTheRequestWouldBe()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = await ConnectClientAsync(server, onAnotherComputer: true);

        var results = await client.RequestBatchAsync([new("GetVersion"), new(KeptRequest), new("GetStreamStatus")], haltOnFailure: true, Ct);

        Assert.True(results[0].Success);
        AssertKept(results[1]);
        Assert.Equal(("GetStreamStatus", false, 0, "OBS skipped this request."), (results[2].RequestType, results[2].Success, results[2].Code, results[2].Comment));
        Assert.Equal(["GetVersion"], server.RequestTypes);

        var first = await client.RequestBatchAsync([new(KeptRequest), new("GetVersion")], haltOnFailure: true, Ct);

        AssertKept(first[0]);
        Assert.False(first[1].Success);
        Assert.Equal(["GetVersion"], server.RequestTypes);
    }

    [Fact]
    public async Task Client_OnThisPc_StillReadsTheStreamSettings()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var client = await ConnectClientAsync(server, onAnotherComputer: false);

        var settings = await client.RequestAsync(KeptRequest, cancellationToken: Ct);
        var results = await client.RequestBatchAsync([new(KeptRequest)], haltOnFailure: true, Ct);

        Assert.False(client.IsOnAnotherComputer);
        Assert.Equal("rtmp_custom", settings.GetProperty("streamServiceType").GetString());
        Assert.True(Assert.Single(results).Success);
        Assert.Equal([KeptRequest, KeptRequest], server.RequestTypes);
    }

    [Fact]
    public async Task Connecting_ToAnotherComputer_LeavesWhereOBSSendsUnknown_WithoutAsking()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = Controller(server, out _, out _);

        var status = await controller.ConnectAsync(Ct);
        await controller.RefreshAsync(Ct);

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.True(controller.Status.OnAnotherComputer);
        Assert.Null(controller.Status.StreamSettingsMatch);
        Assert.Contains("GetVersion", server.RequestTypes);
        Assert.DoesNotContain(KeptRequest, server.RequestTypes);
    }

    [Fact]
    public async Task SetUp_WithoutAllowOBSOnAnotherPc_CopiesNothing_AndSaysToTurnItOn()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = Controller(server, out var secrets, out _);
        await controller.ConnectAsync(Ct);

        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: Ct);

        Assert.False(result.Success);
        Assert.Equal(new ObsSetupStep("backup", "Back up your OBS stream settings", ObsSetupStepState.Skipped, ObsController.RemoteBackupSkipped), result.Steps[1]);
        Assert.Equal((ObsSetupStepState.Failed, ObsController.TurnOnLanFirst), (result.Steps[2].State, result.Steps[2].Detail));
        Assert.All(result.Steps.Skip(3), step => Assert.Equal(ObsSetupStepState.Skipped, step.State));
        Assert.False(secrets.Has(SecretNames.ObsBackup));
        Assert.DoesNotContain(KeptRequest, server.RequestTypes);
        Assert.DoesNotContain("SetStreamServiceSettings", server.RequestTypes);
    }

    [Fact]
    public async Task SetUp_WithAllowOBSOnAnotherPc_PointsThatOBSAtThisPcsNetworkAddress_WithoutReadingItsSettings()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = Controller(server, out var secrets, out var relay);
        relay.LanStatus = new LanIngestStatus(true, LanServer, true, LanIngest.FoundMessage);
        await controller.ConnectAsync(Ct);

        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: Ct);

        Assert.True(result.Success, string.Join(" | ", result.Steps.Select(s => $"{s.Id}: {s.State} {s.Detail}")));
        Assert.Equal(ObsSetupStepState.Skipped, result.Steps[1].State);
        Assert.Equal(ObsSetupStepState.Done, result.Steps[2].State);
        var service = server.Payload("SetStreamServiceSettings");
        Assert.Equal("rtmp_custom", service.GetProperty("streamServiceType").GetString());
        Assert.Equal(LanServer, service.GetProperty("streamServiceSettings").GetProperty("server").GetString());
        Assert.Equal(TestRelay.StreamKey, service.GetProperty("streamServiceSettings").GetProperty("key").GetString());
        Assert.False(secrets.Has(SecretNames.ObsBackup));
        Assert.DoesNotContain(KeptRequest, server.RequestTypes);
        Assert.Null(controller.Status.StreamSettingsMatch);
    }

    [Fact]
    public async Task SetUp_WhenThisPcsNetworkAddressIsUnknown_SaysSo_AndChangesNothing()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = Controller(server, out _, out var relay);
        relay.LanStatus = new LanIngestStatus(true, null, true, LanIngest.NoAddressMessage);
        await controller.ConnectAsync(Ct);

        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: Ct);

        Assert.False(result.Success);
        Assert.Equal((ObsSetupStepState.Failed, LanIngest.NoAddressMessage), (result.Steps[2].State, result.Steps[2].Detail));
        Assert.DoesNotContain("SetStreamServiceSettings", server.RequestTypes);
    }

    [Fact]
    public async Task PuttingTheOldSettingsBack_IsRefused_SoHerKeyNeverCrossesTheNetwork()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = Controller(server, out var secrets, out _);
        secrets.Set(SecretNames.ObsBackup, "{ \"streamServiceType\": \"rtmp_custom\", \"streamServiceSettings\": { \"server\": \"rtmp://old.example/app\", \"key\": \"old-synthetic-key\" } }");
        await controller.ConnectAsync(Ct);

        var refused = await Assert.ThrowsAsync<ObsException>(() => controller.RestoreBackupAsync(Ct));

        Assert.Equal(ObsController.RemoteRestoreBlocked, refused.Message);
        Assert.DoesNotContain("SetStreamServiceSettings", server.RequestTypes);
        Assert.True(secrets.Has(SecretNames.ObsBackup));
    }

    [Fact]
    public async Task OBSOnThisPc_IsSetUpAndCheckedAsBefore()
    {
        await using var server = await FakeObsServer.StartAsync();
        var secrets = new TestSecrets();
        await using var controller = ObsTestFactory.Controller(server.Port, secrets: secrets);

        var status = await controller.ConnectAsync(Ct);
        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: Ct);

        Assert.False(status.OnAnotherComputer);
        Assert.True(status.StreamSettingsMatch);
        Assert.True(result.Success);
        Assert.Equal(ObsSetupStepState.Done, result.Steps[1].State);
        Assert.True(secrets.Has(SecretNames.ObsBackup));
        Assert.Equal("rtmp://127.0.0.1:1935", server.Payload("SetStreamServiceSettings").GetProperty("streamServiceSettings").GetProperty("server").GetString());
        Assert.Contains(KeptRequest, server.RequestTypes);
    }

    private static async Task<ObsWebSocketClient> ConnectClientAsync(FakeObsServer server, bool onAnotherComputer)
    {
        var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1), IsLocalHost = _ => !onAnotherComputer });
        await client.ConnectAsync("127.0.0.1", server.Port, null, Ct);
        server.ClearRequests();
        return client;
    }

    private static ObsController Controller(FakeObsServer server, out TestSecrets secrets, out TestRelay relay)
    {
        secrets = new TestSecrets();
        relay = new TestRelay();
        return ObsTestFactory.Controller(server.Port, secrets: secrets, relay: relay, options: new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1), IsLocalHost = _ => false });
    }

    private static void AssertKept(ObsBatchResult result)
    {
        Assert.False(result.Success);
        Assert.Equal(ObsRequestException.NotSentToAnotherComputer, result.Code);
        Assert.Equal(ObsWebSocketClient.StaysOnThatComputerComment, result.Comment);
    }
}
