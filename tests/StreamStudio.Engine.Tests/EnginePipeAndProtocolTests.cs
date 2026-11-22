using System.Text.RegularExpressions;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Engine.Tests;

public sealed class EnginePipeAndProtocolTests
{
    [Fact]
    public void NewName_contains_prefix_process_id_and_guid()
    {
        var name = EnginePipe.NewName();

        Assert.Matches($"^StreamStudio\\.Engine\\.{Environment.ProcessId}\\.[0-9a-f]{{32}}$", name);
    }

    [Fact]
    public async Task AcceptAsync_rejects_unexpected_client_process()
    {
        var name = EnginePipe.NewName();
        await using var server = EnginePipe.CreateServer(name);
        var clientTask = EnginePipe.ConnectAsync(name, Environment.ProcessId, TimeSpan.FromSeconds(2), CancellationToken.None);
        var wrongPid = Environment.ProcessId == 1 ? 2 : 1;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => EnginePipe.AcceptAsync(server, wrongPid, CancellationToken.None));
        try
        {
            // The client may finish its own check before or after the server hangs up; either way is fine here.
            await using var client = await clientTask;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }

        Assert.False(server.IsConnected);
    }

    [Fact]
    public async Task ConnectAsync_rejects_unexpected_server_process()
    {
        var name = EnginePipe.NewName();
        await using var server = EnginePipe.CreateServer(name);
        var wrongPid = Environment.ProcessId == 1 ? 2 : 1;
        var clientTask = EnginePipe.ConnectAsync(name, wrongPid, TimeSpan.FromSeconds(2), CancellationToken.None);

        try
        {
            await server.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (IOException)
        {
            // The client can reject this server and hang up before the server starts waiting; the rejection is what's tested.
        }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => clientTask);
    }

    [Theory]
    [InlineData(EngineEventSubscription.General, "ExitStarted", true)]
    [InlineData(EngineEventSubscription.Scenes, "SceneCreated", true)]
    [InlineData(EngineEventSubscription.Inputs, "SceneCreated", false)]
    [InlineData(EngineEventSubscription.None, EngineProtocol.NoticeEvent, true)]
    [InlineData(EngineEventSubscription.InputVolumeMeters, "InputVolumeMeters", true)]
    public void Wants_matches_event_subscription_bits(int subscriptions, string eventType, bool wanted) =>
        Assert.Equal(wanted, EngineEventSubscription.Wants(subscriptions, eventType));

    [Theory]
    [InlineData(EngineExitCodes.Ok, "normally")]
    [InlineData(EngineExitCodes.LibobsLoadFailed, "missing or damaged")]
    [InlineData(EngineExitCodes.VisualCppRuntimeTooOld, "Visual C++")]
    [InlineData(12345, "code 12345")]
    public void Describe_explains_exit_codes(int code, string text) =>
        Assert.Contains(text, EngineExitCodes.Describe(code), StringComparison.OrdinalIgnoreCase);
}


