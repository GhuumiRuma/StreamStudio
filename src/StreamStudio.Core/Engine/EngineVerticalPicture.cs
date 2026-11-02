using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Relay;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>Asks the built-in engine to start or stop TikTok's own picture, for the relay.</summary>
internal sealed class EngineVerticalPicture(IEngineSupervisor supervisor, ILogger logger) : IVerticalPictureEngine
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    public async Task<bool> StartAsync(VerticalPicturePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var answer = await SendAsync(plan.ToJson(), StartTimeout, cancellationToken).ConfigureAwait(false);
        var active = answer is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("active", out var value) && value.ValueKind == JsonValueKind.True;
        if (answer is not null)
        {
            logger.LogInformation("Asked the video engine for TikTok's own picture ({Plan}); it's {State}.", plan, active ? "on" : "not on");
        }

        return active;
    }

    public async Task StopAsync(CancellationToken cancellationToken) =>
        await SendAsync(new JsonObject { ["enabled"] = false }, StopTimeout, cancellationToken).ConfigureAwait(false);

    /// <returns>The engine's answer, or null when it isn't running or couldn't answer.</returns>
    private async Task<JsonElement?> SendAsync(JsonObject data, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (supervisor.Current is not { } connection)
        {
            return null;
        }

        try
        {
            return await connection.Channel.RequestAsync(EngineProtocol.SetTikTokStream, data, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineRequestException ex)
        {
            logger.LogWarning("The video engine refused TikTok's own picture: {Reason}", ex.Comment);
        }
        catch (Exception ex) when (ex is EngineDisconnectedException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            logger.LogWarning("The video engine didn't answer about TikTok's own picture: {Reason}", ex.Message);
        }

        return null;
    }
}
