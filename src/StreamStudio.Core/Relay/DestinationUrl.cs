using System.Net;
using System.Net.Sockets;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

public sealed record DestinationUrlResult(bool Success, string? Target, string? Error, IReadOnlyList<string> Warnings)
{
    public static DestinationUrlResult Ok(string target, IReadOnlyList<string>? warnings = null) => new(true, target, null, warnings ?? []);
    public static DestinationUrlResult Fail(string error, IReadOnlyList<string>? warnings = null) => new(false, null, error, warnings ?? []);
}

public sealed record PastedDestinationParts(string? Server, string? Key, IReadOnlyList<string> Warnings);

/// <summary>
/// Whether a server address keeps the stream key private on the way to the platform.
/// </summary>
/// <param name="IsSecure">The address uses a secure connection, which Stream Studio checks before sending anything.</param>
/// <param name="Warning">What to tell her when this address isn't secure and the platform offers a secure connection, or it's a custom server outside the home network.</param>
/// <param name="SecureServer">The platform's secure address to switch to with one click, when there's a known one.</param>
public sealed record ServerSecurity(bool IsSecure, string? Warning, string? SecureServer);

public static class DestinationUrl
{
    public const string NotSecureWarning = "This server isn't secure. People on the same network could see your stream key.";
    public const string StillNotSecureWarning = "Your stream still uses the server that isn't secure. Press Apply now to switch to the secure one.";
    public const string NameAndPasswordWarning = "Remove the user name and password from the server address (the part before the @): Stream Studio can't keep the connection secure with them in it.";
    private static readonly char[] ZeroWidth = ['\u200B', '\u200C', '\u200D', '\u2060', '\uFEFF'];
    private static readonly char[] ServerNameEnd = ['/', '?'];

    public static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var cleaned = new string(value.Where(static c => !char.IsWhiteSpace(c) && !ZeroWidth.Contains(c)).ToArray());
        return cleaned.Trim('\'', '"');
    }

    public static DestinationUrlResult Build(string? server, string? key, DestinationSettings? destination = null)
    {
        var warnings = new List<string>();
        var cleanServer = Clean(server);
        var cleanKey = Clean(key);
        var display = destination?.DisplayName ?? "platform";

        if (string.IsNullOrEmpty(cleanServer))
        {
            return DestinationUrlResult.Fail($"Add your {display} server address.");
        }

        if (string.IsNullOrEmpty(cleanKey))
        {
            return DestinationUrlResult.Fail($"Paste your {display} stream key.");
        }

        if (LooksLikeFullUrl(cleanKey))
        {
            warnings.Add("Looks like you pasted the server into the key box.");
        }

        if (!Uri.TryCreate(cleanServer, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            return DestinationUrlResult.Fail("Use an RTMP server address with a host name.", warnings);
        }

        if (!string.Equals(uri.Scheme, "rtmp", StringComparison.OrdinalIgnoreCase) && !string.Equals(uri.Scheme, "rtmps", StringComparison.OrdinalIgnoreCase))
        {
            return DestinationUrlResult.Fail("Use an RTMP or RTMPS server address.", warnings);
        }

        if (cleanServer.Contains(' ') || cleanKey.Contains(' '))
        {
            return DestinationUrlResult.Fail("Remove spaces from the server address and stream key.", warnings);
        }

        var target = cleanServer.TrimEnd('/') + "/" + cleanKey.TrimStart('/');
        if (IsSecure(uri) && HasNameOrPassword(uri, target))
        {
            // FFmpeg would sign in with them, and when a server asks it to sign in that way it connects a second time
            // without the certificate options it has already used up (rtmpproto.c's reconnect), so that connection
            // wouldn't be checked against Stream Studio's trusted list.
            return DestinationUrlResult.Fail(NameAndPasswordWarning, warnings);
        }

        AddSoftWarnings(destination, cleanServer, cleanKey, warnings);
        return DestinationUrlResult.Ok(target, warnings);
    }

    /// <summary>
    /// Whether FFmpeg could find a user name or password in <paramref name="url"/>: an "@" after "scheme:" (and up to two
    /// slashes) and before the first "/" or "?", where FFmpeg looks for them (av_url_split). One after a "#" counts too,
    /// in case FFmpeg reads the "#" as part of the server's name. .NET reads some addresses differently ("\" as "/", for
    /// example), so this reads the text itself, as FFmpeg does.
    /// </summary>
    internal static bool HasNameOrPassword(string url)
    {
        var colon = url.IndexOf(':');
        if (colon < 0) return false;
        var start = colon + 1;
        for (var slashes = 0; slashes < 2 && start < url.Length && url[start] == '/'; slashes++) start++;
        var end = url.IndexOfAny(ServerNameEnd, start);
        return url.AsSpan(start, (end < 0 ? url.Length : end) - start).Contains('@');
    }

    private static bool HasNameOrPassword(Uri uri, string url) => uri.UserInfo.Length > 0 || HasNameOrPassword(url);

    private static bool IsSecure(Uri uri) => string.Equals(uri.Scheme, "rtmps", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="server"/> is secure and, when it isn't but the platform offers a secure connection, a
    /// warning and the platform's secure address. A custom destination's plain address warns too, with nothing to switch
    /// to, unless the server is on this PC or the home network. TikTok doesn't offer a secure connection, so its servers
    /// never get a warning. A secure server with a user name or password in it isn't used at all (see <see cref="Build"/>),
    /// and says so.
    /// </summary>
    public static ServerSecurity CheckSecurity(string? server, DestinationKind kind)
    {
        var clean = Clean(server);
        if (clean.Length == 0 || !Uri.TryCreate(clean, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return new ServerSecurity(false, null, null);
        if (IsSecure(uri)) return HasNameOrPassword(uri, clean) ? new ServerSecurity(false, NameAndPasswordWarning, null) : new ServerSecurity(true, null, null);
        if (!string.Equals(uri.Scheme, "rtmp", StringComparison.OrdinalIgnoreCase) || uri.IsLoopback || kind == DestinationKind.TikTok) return new ServerSecurity(false, null, null);
        var secure = KnownSecureServer(uri, kind);
        return secure is not null || kind == DestinationKind.Kick || (kind == DestinationKind.Custom && !IsOnHomeNetwork(uri))
            ? new ServerSecurity(false, NotSecureWarning, secure)
            : new ServerSecurity(false, null, null);
    }

    // An address like 192.168.1.50, or a plain computer name like "mediabox" or "nas.local": a server inside the home,
    // where a plain connection doesn't cross the internet.
    private static bool IsOnHomeNetwork(Uri uri)
    {
        var host = uri.DnsSafeHost;
        if (!IPAddress.TryParse(host, out var address))
        {
            return !host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase);
        }

        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? address.IsIPv6LinkLocal || (bytes[0] & 0xFE) == 0xFC
            : bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254);
    }

    /// <summary>
    /// Like <see cref="CheckSecurity(string?, DestinationKind)"/> for the saved server, while she may be live. A running
    /// connection keeps the server it started with until Apply now or the next go-live, so a secure server saved while
    /// the stream still goes out without a secure connection isn't shown as secure yet.
    /// </summary>
    /// <param name="runningIsSecure">Whether the connection that's running now is secure (<see cref="DestinationStatus.Secure"/>); null while none runs.</param>
    public static ServerSecurity CheckSecurity(string? server, DestinationKind kind, bool? runningIsSecure)
    {
        var saved = CheckSecurity(server, kind);
        return saved.IsSecure && runningIsSecure == false ? new ServerSecurity(false, StillNotSecureWarning, null) : saved;
    }

    // The secure address of a known platform server, from Twitch's and YouTube's official ingest lists
    // (https://ingest.twitch.tv/ingests, https://support.google.com/youtube/answer/10364924). Kick and Twitch both
    // receive on Amazon's live-video.net servers, which take secure connections at the same host name.
    private static string? KnownSecureServer(Uri uri, DestinationKind kind)
    {
        var host = uri.IdnHost.ToLowerInvariant();
        var path = uri.AbsolutePath.TrimEnd('/');
        if (host.EndsWith(".live-video.net", StringComparison.Ordinal)) return $"rtmps://{host}{path}{uri.Query}";
        if (host == "twitch.tv" || host.EndsWith(".twitch.tv", StringComparison.Ordinal)) return DestinationSettings.TwitchDefaultServer;
        if (host is "a.rtmp.youtube.com" or "b.rtmp.youtube.com") return $"rtmps://{host[0]}.rtmps.youtube.com{path}{uri.Query}";
        if (host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal)) return DestinationSettings.YouTubeDefaultServer;
        return kind switch
        {
            DestinationKind.Twitch => DestinationSettings.TwitchDefaultServer,
            DestinationKind.YouTube => DestinationSettings.YouTubeDefaultServer,
            _ => null,
        };
    }

    public static PastedDestinationParts SplitPasted(string? text, string? currentServer = null)
    {
        var cleaned = Clean(text);
        var warnings = new List<string>();
        if (string.IsNullOrEmpty(cleaned))
        {
            return new PastedDestinationParts(null, null, warnings);
        }

        if (!LooksLikeFullUrl(cleaned))
        {
            if (LooksLikeKey(cleaned))
            {
                return new PastedDestinationParts(null, cleaned, warnings);
            }

            warnings.Add("That doesn't look like an RTMP address or stream key.");
            return new PastedDestinationParts(null, cleaned, warnings);
        }

        if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var uri))
        {
            return new PastedDestinationParts(null, cleaned, warnings);
        }

        var pathAndQuery = uri.PathAndQuery;
        var queryIndex = pathAndQuery.IndexOf('?');
        var pathOnly = queryIndex >= 0 ? pathAndQuery[..queryIndex] : pathAndQuery;
        var lastSlash = pathOnly.LastIndexOf('/');
        if (lastSlash <= 0 || lastSlash == pathOnly.Length - 1)
        {
            warnings.Add("Paste the full server address and stream key.");
            return new PastedDestinationParts(cleaned, null, warnings);
        }

        var serverPath = pathOnly[..lastSlash];
        var key = pathOnly[(lastSlash + 1)..] + (queryIndex >= 0 ? pathAndQuery[queryIndex..] : string.Empty);
        var builder = new UriBuilder(uri) { Path = serverPath, Query = string.Empty };
        var server = builder.Uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return new PastedDestinationParts(server, key, warnings);
    }

    private static void AddSoftWarnings(DestinationSettings? destination, string server, string key, List<string> warnings)
    {
        if (destination is null)
        {
            return;
        }

        if (destination.Kind == DestinationKind.Twitch && !key.StartsWith("live_", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Twitch keys usually start with live_.");
        }

        if (destination.Kind == DestinationKind.Kick && !key.StartsWith("sk_", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Kick keys usually start with sk_.");
        }

        if (destination.Kind == DestinationKind.TikTok && !server.Contains("tiktok", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("TikTok server addresses usually include tiktok.");
        }
    }

    private static bool LooksLikeFullUrl(string value) => value.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeKey(string value) => value.StartsWith("live_", StringComparison.OrdinalIgnoreCase) || value.StartsWith("stream-", StringComparison.OrdinalIgnoreCase) || value.StartsWith("sk_", StringComparison.OrdinalIgnoreCase) || !value.Contains("://", StringComparison.Ordinal);
}
