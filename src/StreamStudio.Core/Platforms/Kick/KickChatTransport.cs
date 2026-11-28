using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.Kick;

internal interface IKickChatTransport
{
    Task RunAsync(KickChatCredentials credentials, Action connected, Action<string> message, CancellationToken cancellationToken);
}

internal sealed class KickChatRejectedException : Exception;

internal sealed class KickChatTransport : IKickChatTransport
{
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private const int MaxResponseBytes = 16 * 1024;
    private readonly ISecretRegistry _masker;
    private readonly Func<HttpMessageHandler> _handlerFactory;

    public KickChatTransport(ISecretRegistry masker)
        : this(masker, () => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal KickChatTransport(ISecretRegistry masker, Func<HttpMessageHandler> handlerFactory)
    {
        _masker = masker;
        _handlerFactory = handlerFactory;
    }

    public async Task RunAsync(KickChatCredentials credentials, Action connected, Action<string> message, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(_handlerFactory())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, credentials.Endpoint);
        request.Headers.Add("x-functions-key", credentials.Key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new KickChatRejectedException();
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new InvalidDataException("Kick chat answer is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes) throw new InvalidDataException("Kick chat answer is too large.");
            buffer.Write(chunk, 0, read);
        }

        using var json = JsonDocument.Parse(buffer.ToArray());
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("url", out var urlValue) || urlValue.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("accessToken", out var tokenValue) || tokenValue.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(urlValue.GetString(), UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps
            || !url.Host.EndsWith(".service.signalr.net", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Fragment)
            || string.IsNullOrWhiteSpace(tokenValue.GetString()))
            throw new InvalidDataException("Kick chat returned an unexpected connection.");

        var token = tokenValue.GetString()!;
        _masker.Register(token);
        await using var connection = new HubConnectionBuilder().WithUrl(url, options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
        }).Build();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string>("kickMessage", message);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync(cancellationToken).ConfigureAwait(false);
        connected();
        await closed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
