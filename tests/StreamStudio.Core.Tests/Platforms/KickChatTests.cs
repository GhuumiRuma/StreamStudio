using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Platforms.Kick;
using StreamStudio.Core.Security;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickChatTests
{
    private const string Endpoint = "https://relay.example.com/api/kick/negotiate";
    private const string Message = """{"message_id":"one","sender":{"username":"viewer"},"content":"<hello>","created_at":"2026-01-02T03:04:05Z"}""";

    [Fact]
    public void Parser_reads_plain_text_and_rejects_malformed_or_oversized_messages()
    {
        var parsed = KickChatParser.Parse(Message, TimeProvider.System);
        Assert.NotNull(parsed);
        Assert.Equal("one", parsed.Id);
        Assert.Equal("viewer", parsed.UserLogin);
        Assert.Equal("<hello>", parsed.PlainText);
        Assert.Equal(ChatPlatform.Kick, parsed.Platform);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), parsed.Timestamp);
        Assert.Null(KickChatParser.Parse("{", TimeProvider.System));
        Assert.Null(KickChatParser.Parse("""{"message_id":"x","sender":{},"content":"hello"}""", TimeProvider.System));
        Assert.Null(KickChatParser.Parse(Message.Replace("<hello>", new string('a', 4097)), TimeProvider.System));
    }

    [Theory]
    [InlineData("http://relay.example.com/api/kick/negotiate")]
    [InlineData("https://user@relay.example.com/api/kick/negotiate")]
    [InlineData("https://relay.example.com/api/kick/negotiate?key=secret")]
    [InlineData("https://relay.example.com/api/kick/negotiate#fragment")]
    public void Settings_reject_unsafe_addresses_without_overwriting_existing_credentials(string endpoint)
    {
        var store = new TestSecrets();
        using var settings = new KickChatSettings(store, new SecretMasker(null));
        Assert.True(settings.Save(Endpoint, "key-one"));
        Assert.False(settings.Save(endpoint, "key-two"));
        Assert.Equal(new KickChatCredentials(Endpoint, "key-one"), settings.Read());
    }

    [Fact]
    public void Settings_save_and_clear_credentials_together_and_mask_the_key()
    {
        var store = new TestSecrets();
        var masker = new SecretMasker(null);
        using var settings = new KickChatSettings(store, masker);
        var changes = 0;
        settings.Changed += (_, _) => changes++;
        Assert.True(settings.Save(Endpoint, " private-key "));
        Assert.Equal(new KickChatCredentials(Endpoint, "private-key"), settings.Read());
        Assert.DoesNotContain("private-key", masker.Mask("private-key"));
        Assert.False(settings.Save(Endpoint, "bad\r\nkey"));
        settings.Clear();
        Assert.Null(settings.Read());
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Negotiation_reports_rejected_pairing_keys(HttpStatusCode status)
    {
        var handler = new ReplyHandler(_ => new HttpResponseMessage(status));
        var transport = new KickChatTransport(new SecretMasker(null), () => handler);
        await Assert.ThrowsAsync<KickChatRejectedException>(() =>
            transport.RunAsync(new(Endpoint, "private-key"), () => { }, _ => { }, CancellationToken.None));
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("private-key", handler.Key);
    }

    [Theory]
    [InlineData("""{"url":"http://example.service.signalr.net/client","accessToken":"token"}""")]
    [InlineData("""{"url":"https://example.service.signalr.net.attacker.example/client","accessToken":"token"}""")]
    [InlineData("""{"url":"https://user@example.service.signalr.net/client","accessToken":"token"}""")]
    [InlineData("""{"url":"https://example.service.signalr.net/client","accessToken":""}""")]
    public async Task Negotiation_rejects_untrusted_responses(string body)
    {
        var transport = Transport(HttpStatusCode.OK, body);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            transport.RunAsync(new(Endpoint, "key"), () => { }, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task Negotiation_rejects_redirects_malformed_and_oversized_answers()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Transport(HttpStatusCode.Redirect, "")
            .RunAsync(new(Endpoint, "key"), () => { }, _ => { }, CancellationToken.None));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => Transport(HttpStatusCode.OK, "{")
            .RunAsync(new(Endpoint, "key"), () => { }, _ => { }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => Transport(HttpStatusCode.OK, new string('x', 16385))
            .RunAsync(new(Endpoint, "key"), () => { }, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task Source_connects_on_demand_deduplicates_and_ignores_old_connections()
    {
        using var settings = new KickChatSettings(new TestSecrets(), new SecretMasker(null));
        var transport = new FakeTransport();
        await using var source = new KickChatSource(settings, transport, TimeProvider.System, NullLogger<KickChatSource>.Instance);
        var messages = new ConcurrentQueue<ChatMessage>();
        source.MessageReceived += (_, message) => messages.Enqueue(message);
        source.SetWanted(true);
        Assert.Equal(ChatConnectionState.NotSetUp, source.Status.State);
        Assert.True(settings.Save(Endpoint, "first-key"));
        var first = await transport.NextAsync();
        first.Connected();
        first.Message(Message);
        first.Message(Message);
        Assert.Single(messages);
        Assert.True(settings.Save(Endpoint, "second-key"));
        var second = await transport.NextAsync();
        first.Message(Message.Replace("one", "old"));
        second.Connected();
        second.Message(Message);
        Assert.Equal(2, messages.Count);
        Assert.Equal("second-key", second.Credentials.Key);
        source.SetWanted(false);
        second.Message(Message.Replace("one", "late"));
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatConnectionState.Off, source.Status.State);
    }

    [Fact]
    public async Task Source_reconnects_after_interruption_but_stops_after_rejection()
    {
        using var settings = new KickChatSettings(new TestSecrets(), new SecretMasker(null));
        Assert.True(settings.Save(Endpoint, "key"));
        var transport = new FakeTransport();
        await using var source = new KickChatSource(settings, transport, TimeProvider.System, NullLogger<KickChatSource>.Instance);
        var messages = new ConcurrentQueue<ChatMessage>();
        source.MessageReceived += (_, message) => messages.Enqueue(message);
        source.SetWanted(true);
        var first = await transport.NextAsync();
        first.Message(Message);
        first.Fail(new IOException());
        var second = await transport.NextAsync();
        second.Message(Message);
        Assert.Single(messages);
        second.Fail(new KickChatRejectedException());
        await WaitUntilAsync(() => source.Status.State == ChatConnectionState.Failed);
        Assert.Equal("Check your Kick chat pairing key.", source.Status.Problem);
    }

    private static KickChatTransport Transport(HttpStatusCode status, string body) =>
        new(new SecretMasker(null), () => new ReplyHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Key = request.Headers.GetValues("x-functions-key").Single();
            return Task.FromResult(reply(request));
        }
    }

    private sealed class FakeTransport : IKickChatTransport
    {
        private readonly Channel<Call> _calls = Channel.CreateUnbounded<Call>();
        public async Task RunAsync(KickChatCredentials credentials, Action connected, Action<string> message, CancellationToken cancellationToken)
        {
            var call = new Call(credentials, connected, message);
            await _calls.Writer.WriteAsync(call, cancellationToken);
            await call.Completion.Task.WaitAsync(cancellationToken);
        }

        public async Task<Call> NextAsync() => await _calls.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
    }

    private sealed record Call(KickChatCredentials Credentials, Action Connected, Action<string> Message)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Fail(Exception exception) => Completion.TrySetException(exception);
    }
}
