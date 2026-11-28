using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Azure;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace StreamStudio.KickWebhook;

internal sealed class KickWebhook(KickPublicKey publicKey, KickDelivery delivery, ILogger<KickWebhook> logger)
{
    private const int MaxBodyBytes = 64 * 1024;

    [Function("KickWebhook")]
    public async Task<HttpResponseData> ReceiveAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "kick/webhook")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        var id = Header(request, "Kick-Event-Message-Id");
        var timestamp = Header(request, "Kick-Event-Message-Timestamp");
        var signature = Header(request, "Kick-Event-Signature");
        if (id is null || timestamp is null || signature is null)
            return Result(request, HttpStatusCode.BadRequest);

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return Result(request, HttpStatusCode.RequestEntityTooLarge);
            buffer.Write(chunk, 0, read);
        }

        var body = buffer.ToArray();
        KickEventDecision decision;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(await publicKey.GetAsync(cancellationToken));
            decision = KickEvent.Check(id, timestamp, signature, Header(request, "Kick-Event-Type"),
                Header(request, "Kick-Event-Version"), body, Environment.GetEnvironmentVariable("KICK_BROADCASTER_ID"), rsa,
                DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or CryptographicException or JsonException or ArgumentException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Unable to verify a Kick webhook because the public key is unavailable.");
            return Result(request, HttpStatusCode.ServiceUnavailable);
        }

        if (decision == KickEventDecision.NotConfigured)
        {
            logger.LogError("The Kick broadcaster ID is not configured.");
            return Result(request, HttpStatusCode.ServiceUnavailable);
        }

        if (decision != KickEventDecision.Deliver)
        {
            return Result(request, decision switch
            {
                KickEventDecision.Ignore => HttpStatusCode.OK,
                KickEventDecision.Unauthorized => HttpStatusCode.Unauthorized,
                KickEventDecision.WrongChannel => HttpStatusCode.Forbidden,
                _ => HttpStatusCode.BadRequest
            });
        }

        try
        {
            return Result(request, await delivery.SendAsync(id, System.Text.Encoding.UTF8.GetString(body), cancellationToken)
                ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception ex) when (ex is RequestFailedException or HttpRequestException or InvalidDataException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("A Kick delivery could not be forwarded; Kick can retry.");
            return Result(request, HttpStatusCode.ServiceUnavailable);
        }
    }

    private static string? Header(HttpRequestData request, string name)
    {
        if (!request.Headers.TryGetValues(name, out var values)) return null;
        using var enumerator = values.GetEnumerator();
        if (!enumerator.MoveNext()) return null;
        var value = enumerator.Current;
        return enumerator.MoveNext() ? null : value;
    }

    private static HttpResponseData Result(HttpRequestData request, HttpStatusCode status) => request.CreateResponse(status);
}
