using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

internal sealed record MediaMtxRuntimeSecrets(string PublishKey, string ReaderPassword, string ApiPassword);

/// <param name="ReaderUrl">Where the relay reads the normal picture.</param>
/// <param name="VerticalReaderUrl">Where the relay reads the built-in engine's own TikTok picture.</param>
/// <param name="UsersJson">Who may send and read (MediaMTX's <c>authInternalUsers</c>), as written in <paramref name="Text"/>.</param>
internal sealed record MediaMtxConfigDocument(string Text, string ConfigPath, int ApiPort, string ReaderUrl, string ApiBaseUrl, string VerticalReaderUrl, string UsersJson);

/// <summary>Where the relay listens for the normal picture, and who may send it.</summary>
/// <param name="OnHomeNetwork">"Allow OBS on another PC": listen on every network, and let her other PC send too.</param>
/// <param name="OtherPcAddresses">Her other PC's addresses (only used with <paramref name="OnHomeNetwork"/>).</param>
internal sealed record MediaMtxIngestOptions(int IngestPort, bool OnHomeNetwork, IReadOnlyList<IPAddress> OtherPcAddresses)
{
    /// <summary>The options for these settings before her other PC has been looked up (so only this PC may send).</summary>
    public static MediaMtxIngestOptions From(AppSettings settings) => new(settings.Relay.IngestPort, LanIngest.IsWanted(settings), []);
}

internal static class MediaMtxConfig
{
    /// <summary>The normal picture, from OBS or the built-in engine.</summary>
    public const string LivePath = "live";

    /// <summary>The built-in engine's own TikTok picture, which the relay forwards as it is.</summary>
    public const string VerticalPath = "vertical";

    public const string FileName = "mediamtx-streamstudio.yml";

    public static MediaMtxConfigDocument Create(AppSettings settings, string runtimeDir, int apiPort, MediaMtxRuntimeSecrets secrets) =>
        Create(MediaMtxIngestOptions.From(settings), runtimeDir, apiPort, secrets);

    /// <summary>
    /// Writes MediaMTX's settings. Only this PC may send the normal picture, unless "Allow OBS on another PC" is on: then
    /// her other PC may send too, and a picture that's already arriving can't be pushed off by another sender. Reading
    /// the picture and the control API stay on this PC. When only who may send changes while MediaMTX runs, the relay
    /// also tells it through the control API (<see cref="IMediaMtxApi.SetUsersAsync"/>), and the picture that's arriving
    /// keeps going.
    /// </summary>
    public static MediaMtxConfigDocument Create(MediaMtxIngestOptions ingest, string runtimeDir, int apiPort, MediaMtxRuntimeSecrets secrets)
    {
        Directory.CreateDirectory(runtimeDir);
        var ingestAddress = ingest.OnHomeNetwork ? $"0.0.0.0:{ingest.IngestPort}" : $"127.0.0.1:{ingest.IngestPort}";
        var users = UsersJson(ingest, secrets);
        var text = "{"
            + "\"logLevel\":\"info\","
            + "\"logDestinations\":[\"stdout\"],"
            + "\"api\":true,\"apiAddress\":\"127.0.0.1:" + apiPort + "\","
            + "\"metrics\":false,\"pprof\":false,"
            + "\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,"
            + "\"rtmp\":true,\"rtmpAddress\":\"" + ingestAddress + "\",\"rtmpEncryption\":\"no\","
            + "\"authMethod\":\"internal\","
            + "\"authInternalUsers\":" + users + ","
            // On the home network a second sender is turned away instead of replacing hers. On this PC alone a
            // reconnecting OBS or engine may still replace its own stalled connection right away (MediaMTX's default).
            + "\"paths\":{\"" + LivePath + "\":{\"source\":\"publisher\"" + (ingest.OnHomeNetwork ? ",\"overridePublisher\":false" : string.Empty) + "},\"" + VerticalPath + "\":{\"source\":\"publisher\"}}}";
        var path = Path.Combine(runtimeDir, FileName);
        WriteAtomically(path, text);
        var readerUrl = $"rtmp://127.0.0.1:{ingest.IngestPort}/{LivePath}?user=relay&pass={secrets.ReaderPassword}";
        var verticalReaderUrl = $"rtmp://127.0.0.1:{ingest.IngestPort}/{VerticalPath}?user=relay&pass={secrets.ReaderPassword}";
        return new MediaMtxConfigDocument(text, path, apiPort, readerUrl, $"http://127.0.0.1:{apiPort}", verticalReaderUrl, users);
    }

    /// <summary>MediaMTX's users: who may send each picture, who may read them, and who may use the control API.</summary>
    private static string UsersJson(MediaMtxIngestOptions ingest, MediaMtxRuntimeSecrets secrets)
    {
        var livePublishers = ingest.OnHomeNetwork ? LanIngest.AllowedRanges(ingest.OtherPcAddresses) : LanIngest.LoopbackRanges;
        var thisPc = JsonSerializer.Serialize(LanIngest.LoopbackRanges);
        return "["
            + "{\"user\":\"publisher\",\"pass\":\"" + HashPassword(secrets.PublishKey) + "\",\"ips\":" + JsonSerializer.Serialize(livePublishers) + ",\"permissions\":[{\"action\":\"publish\",\"path\":\"" + LivePath + "\"}]},"
            // Only this PC publishes TikTok's own picture: the built-in engine runs here.
            + "{\"user\":\"publisher\",\"pass\":\"" + HashPassword(secrets.PublishKey) + "\",\"ips\":" + thisPc + ",\"permissions\":[{\"action\":\"publish\",\"path\":\"" + VerticalPath + "\"}]},"
            + "{\"user\":\"relay\",\"pass\":\"" + HashPassword(secrets.ReaderPassword) + "\",\"ips\":" + thisPc + ",\"permissions\":[{\"action\":\"read\",\"path\":\"" + LivePath + "\"},{\"action\":\"read\",\"path\":\"" + VerticalPath + "\"}]},"
            + "{\"user\":\"studio\",\"pass\":\"" + HashPassword(secrets.ApiPassword) + "\",\"ips\":" + thisPc + ",\"permissions\":[{\"action\":\"api\"}]}"
            + "]";
    }

    public static string HashPassword(string password)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        return "sha256:" + Convert.ToBase64String(hash);
    }

    /// <summary>Replaces the file in one step, so a running MediaMTX never reads half of it.</summary>
    private static void WriteAtomically(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }
}


