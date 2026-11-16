using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Engine.Tests;

public sealed class EngineChannelTests
{
    [Fact]
    public async Task RequestAsync_returns_reply_data()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = request => request.Reply(new JsonObject { ["answer"] = 42 });
        pair.Start();

        var response = await pair.Client.RequestAsync("Ask", new JsonObject { ["q"] = true }, TimeSpan.FromSeconds(2));

        Assert.Equal(42, response.GetProperty("answer").GetInt32());
    }

    [Fact]
    public async Task RequestAsync_throws_request_exception_for_failure_response()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = request => request.Fail(EngineStatus.ResourceNotFound, "missing");
        pair.Start();

        var ex = await Assert.ThrowsAsync<EngineRequestException>(() => pair.Client.RequestAsync("Find", timeout: TimeSpan.FromSeconds(2)));

        Assert.Equal("Find", ex.RequestType);
        Assert.Equal(EngineStatus.ResourceNotFound, ex.Code);
        Assert.Equal("missing", ex.Comment);
    }

    [Fact]
    public async Task RequestAsync_times_out_with_request_type_in_message()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = _ => { };
        pair.Start();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => pair.Client.RequestAsync("Slow", timeout: TimeSpan.FromMilliseconds(50)));

        Assert.Contains("Slow", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestAsync_observes_cancellation()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = _ => { };
        pair.Start();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pair.Client.RequestAsync("Cancel", timeout: TimeSpan.FromSeconds(5), cancellationToken: cts.Token));
    }

    [Fact]
    public async Task SendEvent_delivers_events()
    {
        await using var pair = await ChannelPair.CreateAsync();
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Client.EventReceived += (type, data) => seen.TrySetResult(type + ":" + data.GetProperty("value").GetString());
        pair.Start();

        Assert.True(pair.Server.SendEvent("Notice", new JsonObject { ["value"] = "ok" }));

        Assert.Equal("Notice:ok", await seen.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task SendEvent_with_a_writer_delivers_what_it_wrote()
    {
        await using var pair = await ChannelPair.CreateAsync();
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Client.EventReceived += (type, data) => seen.TrySetResult(type + ":" + data.GetRawText());
        pair.Start();

        Assert.True(pair.Server.SendEvent("InputVolumeMeters", 0.5f, static (writer, level) =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("inputs");
            writer.WriteNumberValue(level);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }, droppable: true));

        Assert.Equal("InputVolumeMeters:{\"inputs\":[0.5]}", await seen.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        pair.Server.Close();
        Assert.False(pair.Server.SendEvent("Late", 0, static (_, _) => throw new InvalidOperationException("Not written once closed.")));
    }

    [Fact]
    public async Task Big_messages_and_the_small_ones_after_them_arrive_intact()
    {
        await using var pair = await ChannelPair.CreateAsync();
        var big = new string('x', 300_000);
        pair.Server.RequestReceived = request => request.Reply(new JsonObject { ["text"] = request.Type == "Big" ? big : "small" });
        pair.Start();

        var first = await pair.Client.RequestAsync("Big", timeout: TimeSpan.FromSeconds(5));
        var second = await pair.Client.RequestAsync("Small", timeout: TimeSpan.FromSeconds(5));

        Assert.Equal(big, first.GetProperty("text").GetString());
        Assert.Equal("small", second.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Droppable_events_can_be_dropped_without_blocking_control_replies()
    {
        await using var pair = await ChannelPair.CreateAsync(droppableCapacity: 1);
        pair.Client.RequestReceived = request => request.Reply(new JsonObject { ["ok"] = true });
        pair.Start();

        for (var i = 0; i < 2000; i++)
        {
            Assert.True(pair.Server.SendEvent("InputVolumeMeters", new JsonObject { ["n"] = i }, droppable: true));
        }

        var response = await pair.Server.RequestAsync("Ping", timeout: TimeSpan.FromSeconds(2));

        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.True(pair.Server.DroppedEvents > 0);
    }

    [Fact]
    public async Task Close_completes_and_fails_pending_requests()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = _ => { };
        Exception? closedReason = new InvalidOperationException("not closed yet");
        pair.Client.Closed += reason => closedReason = reason;
        pair.Start();
        var pending = pair.Client.RequestAsync("Never", timeout: TimeSpan.FromSeconds(10));

        pair.Client.Close();

        await Assert.ThrowsAsync<EngineDisconnectedException>(() => pending);
        Assert.Null(await pair.Client.Completion.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Null(closedReason);
        Assert.False(pair.Client.SendEvent("Nope"));
    }

    [Fact]
    public async Task Other_side_disappearing_fails_pending_request_quickly()
    {
        await using var pair = await ChannelPair.CreateAsync();
        pair.Server.RequestReceived = _ => { };
        pair.Start();
        var pending = pair.Client.RequestAsync("Wait", timeout: TimeSpan.FromSeconds(10));

        pair.Server.Close();

        await Assert.ThrowsAsync<EngineDisconnectedException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(pair.Client.IsOpen);
    }

    [Fact]
    public async Task Handler_exceptions_are_reported_and_request_fails()
    {
        await using var pair = await ChannelPair.CreateAsync();
        var handlerFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Server.HandlerFailed += ex => handlerFailure.TrySetResult(ex);
        pair.Server.RequestReceived = _ => throw new InvalidOperationException("boom");
        pair.Start();

        var ex = await Assert.ThrowsAsync<EngineRequestException>(() => pair.Client.RequestAsync("Boom", timeout: TimeSpan.FromSeconds(2)));

        Assert.Equal(EngineStatus.RequestProcessingFailed, ex.Code);
        Assert.Equal("boom", (await handlerFailure.Task.WaitAsync(TimeSpan.FromSeconds(2))).Message);
    }

    [Fact]
    public async Task DrainAsync_waits_until_queued_messages_are_written()
    {
        await using var pair = await ChannelPair.CreateAsync();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Client.EventReceived += (_, _) => seen.TrySetResult();
        pair.Start();

        Assert.True(pair.Server.SendEvent("Notice"));

        Assert.True(await pair.Server.DrainAsync(TimeSpan.FromSeconds(2)));
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private sealed class ChannelPair : IAsyncDisposable
    {
        private readonly NamedPipeServerStream _serverStream;
        private readonly NamedPipeClientStream _clientStream;

        private ChannelPair(NamedPipeServerStream serverStream, NamedPipeClientStream clientStream, int droppableCapacity)
        {
            _serverStream = serverStream;
            _clientStream = clientStream;
            Server = new EngineChannel(serverStream, droppableCapacity);
            Client = new EngineChannel(clientStream, droppableCapacity);
        }

        public EngineChannel Server { get; }

        public EngineChannel Client { get; }

        public static async Task<ChannelPair> CreateAsync(int droppableCapacity = 64)
        {
            var name = EnginePipe.NewName();
            var server = EnginePipe.CreateServer(name);
            var clientTask = EnginePipe.ConnectAsync(name, Environment.ProcessId, TimeSpan.FromSeconds(2), CancellationToken.None);
            await EnginePipe.AcceptAsync(server, Environment.ProcessId, CancellationToken.None);
            return new ChannelPair(server, await clientTask, droppableCapacity);
        }

        public void Start()
        {
            Server.Start();
            Client.Start();
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Client.DisposeAsync();
            await _serverStream.DisposeAsync();
            await _clientStream.DisposeAsync();
        }
    }
}
