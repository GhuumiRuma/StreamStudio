using System.Text.Json.Nodes;

namespace StreamStudio.Core.Relay;

/// <summary>
/// TikTok's own picture, which the built-in engine makes from her TikTok layout and sends to the local relay next to
/// the normal one. The relay forwards it as it is, instead of re-encoding the middle of the normal picture.
/// </summary>
/// <param name="Key">Where the engine sends it on the local relay. It holds the relay's password, so it's a secret.</param>
/// <param name="MaxFps">
/// The most frames a second, or 0 for every frame the normal picture has. The engine sends every frame up to this and
/// skips frames above it, so it's never more than the normal picture has.
/// </param>
/// <param name="Encoder">"auto" (the graphics card when there is one), "nvenc" or "x264".</param>
internal sealed record VerticalPicturePlan(string Key, int Width, int Height, int BitrateKbps, int MaxFps, string Encoder)
{
    /// <summary>
    /// The Best picture's ceiling. TikTok's own LIVE Studio goes up to 60 frames a second and suggests 1080p at 60 for
    /// games, so with 1080p at 60 for Twitch, TikTok gets 60 too.
    /// </summary>
    public const int TikTokMaxFps = 60;

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["enabled"] = true,
            ["key"] = Key,
            ["width"] = Width,
            ["height"] = Height,
            ["bitrateKbps"] = BitrateKbps,
            ["encoder"] = Encoder,
        };
        if (MaxFps > 0)
        {
            json["maxFps"] = MaxFps;
        }

        return json;
    }

    /// <summary>For logs: never the key.</summary>
    public override string ToString() =>
        $"{Width}x{Height}, {BitrateKbps} kbps, {(MaxFps > 0 ? $"up to {MaxFps} fps" : "every frame")}, {Encoder} encoder";
}

/// <summary>Starts and stops the built-in engine's TikTok picture.</summary>
internal interface IVerticalPictureEngine
{
    /// <summary>Asks the engine to send it (or to switch to this plan). It starts at once while the engine is streaming.</summary>
    /// <returns>True when the engine is sending it now.</returns>
    Task<bool> StartAsync(VerticalPicturePlan plan, CancellationToken cancellationToken);

    /// <summary>Stops it, and stops the engine from starting it with the next stream.</summary>
    Task StopAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Lets the relay reach the built-in engine without depending on it: the engine's supervisor already depends on the
/// relay. The engine's registration attaches the engine.
/// </summary>
internal sealed class VerticalPictureLink
{
    private IVerticalPictureEngine? _engine;

    public IVerticalPictureEngine? Engine => Volatile.Read(ref _engine);

    public void Attach(IVerticalPictureEngine engine) => Volatile.Write(ref _engine, engine);
}
