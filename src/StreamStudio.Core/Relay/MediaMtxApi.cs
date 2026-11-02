using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace StreamStudio.Core.Relay;

internal interface IMediaMtxApi
{
    /// <summary>What MediaMTX is receiving on <paramref name="path"/>, or null while nothing is sent there.</summary>
    Task<IngestInfo?> GetPathAsync(MediaMtxConfigDocument config, string apiPassword, string path, CancellationToken cancellationToken);

    /// <summary>
    /// Tells the running MediaMTX who may send and read, as in <paramref name="config"/>. It answers once it has accepted
    /// the list, and applies it next, in order with any other change. MediaMTX also reloads its rewritten settings file,
    /// but it ignores changes to that file's folder for a second after each reload, so the file alone can be missed.
    /// </summary>
    Task SetUsersAsync(MediaMtxConfigDocument config, string apiPassword, CancellationToken cancellationToken);
}

internal static class MediaMtxApiExtensions
{
    /// <summary>What MediaMTX is receiving as the normal picture, or null while nothing is sent.</summary>
    public static Task<IngestInfo?> GetLiveAsync(this IMediaMtxApi api, MediaMtxConfigDocument config, string apiPassword, CancellationToken cancellationToken) =>
        api.GetPathAsync(config, apiPassword, MediaMtxConfig.LivePath, cancellationToken);
}

internal sealed class MediaMtxApi(HttpClient http) : IMediaMtxApi
{
    public async Task<IngestInfo?> GetPathAsync(MediaMtxConfigDocument config, string apiPassword, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, config.ApiBaseUrl + "/v3/paths/get/" + Uri.EscapeDataString(path));
        request.Headers.Authorization = Credentials(apiPassword);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ParseLive(document.RootElement);
    }

    public async Task SetUsersAsync(MediaMtxConfigDocument config, string apiPassword, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, config.ApiBaseUrl + "/v3/config/global/patch")
        {
            Content = new StringContent(UsersPatch(config), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = Credentials(apiPassword);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    internal static string UsersPatch(MediaMtxConfigDocument config) => "{\"authInternalUsers\":" + config.UsersJson + "}";

    private static AuthenticationHeaderValue Credentials(string apiPassword) =>
        new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("studio:" + apiPassword)));

    internal static IngestInfo? ParseLive(JsonElement root)
    {
        var available = root.TryGetProperty("available", out var ap) ? ap.GetBoolean() : root.TryGetProperty("ready", out var rp) && rp.GetBoolean();
        if (!available)
        {
            return null;
        }

        string? video = null;
        string? audio = null;
        int? width = null;
        int? height = null;
        if (root.TryGetProperty("tracks2", out var tracks))
        {
            foreach (var track in tracks.EnumerateArray())
            {
                var codec = track.TryGetProperty("codec", out var cp) ? cp.GetString() : null;
                if (codec is null)
                {
                    continue;
                }

                if (IsVideoCodec(codec))
                {
                    video ??= codec;
                    if (track.TryGetProperty("codecProps", out var props))
                    {
                        if (props.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi)) width = wi;
                        if (props.TryGetProperty("height", out var h) && h.TryGetInt32(out var he)) height = he;
                    }
                }
                else
                {
                    audio ??= codec;
                }
            }
        }

        var inboundBytes = root.TryGetProperty("inboundBytes", out var bytes) && bytes.TryGetInt64(out var value) ? value : 0;
        return new IngestInfo(video, width, height, audio, inboundBytes);
    }

    internal static bool IsVideoCodec(string codec) => codec.Contains("H264", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("H265", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("HEVC", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("AV1", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("VP8", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("VP9", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("MPEG-4 Video", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("MPEG-1", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("MPEG-2", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("M-JPEG", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("MJPEG", StringComparison.OrdinalIgnoreCase)
        || codec.Contains("AVC", StringComparison.OrdinalIgnoreCase);
}

