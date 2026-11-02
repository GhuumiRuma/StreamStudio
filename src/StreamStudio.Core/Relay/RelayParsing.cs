using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

internal sealed record FfmpegProgress(TimeSpan? OutputTime, double? BitrateKbps, double? Speed, bool Ended);

internal sealed class FfmpegProgressParser
{
    private readonly Dictionary<string, string> _block = new(StringComparer.OrdinalIgnoreCase);

    public FfmpegProgress? AddLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains('='))
        {
            return null;
        }

        var split = line.IndexOf('=');
        var key = line[..split].Trim();
        var value = line[(split + 1)..].Trim();
        _block[key] = value;
        if (!string.Equals(key, "progress", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var result = new FfmpegProgress(ParseTime(), ParseBitrate(), ParseSpeed(), string.Equals(value, "end", StringComparison.OrdinalIgnoreCase));
        _block.Clear();
        return result;
    }

    private TimeSpan? ParseTime()
    {
        if (_block.TryGetValue("out_time_us", out var us) && long.TryParse(us, CultureInfo.InvariantCulture, out var microseconds))
        {
            return TimeSpan.FromTicks(microseconds * 10);
        }

        if (_block.TryGetValue("out_time_ms", out var ms) && long.TryParse(ms, CultureInfo.InvariantCulture, out var milliseconds))
        {
            return TimeSpan.FromMilliseconds(milliseconds);
        }

        return _block.TryGetValue("out_time", out var text) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private double? ParseSpeed()
    {
        if (!_block.TryGetValue("speed", out var text))
        {
            return null;
        }

        text = text.TrimEnd('x');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) ? speed : null;
    }

    private double? ParseBitrate()
    {
        if (!_block.TryGetValue("bitrate", out var text) || text.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        text = text.Replace("kbits/s", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bitrate) ? bitrate : null;
    }
}

internal static partial class RelayErrorMapper
{
    /// <param name="recent">FFmpeg's last lines from this attempt (masked): its very last line often only says "I/O error".</param>
    public static string Map(DestinationSettingsSnapshot destination, string detail, TimeSpan runtime, IReadOnlyList<string>? recent = null)
    {
        var lower = detail.ToLowerInvariant();
        recent ??= [];
        // FFmpeg refused the platform's certificate, before it sent anything.
        if (IsSecureProblem(detail) || FindSecureProblem(recent) is not null)
        {
            return SecureConnectionFailed(destination, clockLooksWrong: false);
        }

        if (IsUnreachable(lower))
        {
            return $"Couldn't reach {destination.DisplayName}'s server — check your internet connection and the server address.";
        }

        // The secure connection broke down right away for another reason (a network that blocks or tampers with it).
        if (runtime < TimeSpan.FromSeconds(10) && (IsTlsProblem(detail) || recent.Any(IsTlsProblem)))
        {
            return SecureConnectionTrouble(destination);
        }

        if (runtime < TimeSpan.FromSeconds(10) && (lower.Contains("broken pipe", StringComparison.Ordinal) || lower.Contains("connection reset", StringComparison.Ordinal) || lower.Contains("i/o error", StringComparison.Ordinal) || lower.Contains("eof", StringComparison.Ordinal) || lower.Contains("server error", StringComparison.Ordinal) || lower.Contains("publish", StringComparison.Ordinal)))
        {
            return destination.Kind == DestinationKind.TikTok
                ? "TikTok closed the connection — the stream key may be wrong or expired. TikTok keys change every session: paste today's key."
                : $"{destination.DisplayName} closed the connection — the stream key may be wrong or expired.";
        }

        return $"{destination.DisplayName} stopped streaming. Stream Studio will try again.";
    }

    /// <summary>
    /// A secure connection to the platform couldn't be made, so nothing was sent, her key included. Stream Studio never
    /// falls back to a connection that isn't secure; it keeps trying.
    /// </summary>
    public static string SecureConnectionFailed(DestinationSettingsSnapshot destination, bool clockLooksWrong) => clockLooksWrong
        ? $"Couldn't make a secure connection to {destination.DisplayName}, so your stream key wasn't sent. Your PC's date or time may be wrong: check them in Windows Settings → Time & language. Stream Studio keeps trying."
        : $"Couldn't make a secure connection to {destination.DisplayName}, so your stream key wasn't sent. Check that your PC's date and time are right, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.";

    /// <summary>
    /// Stream Studio couldn't get its list of servers to trust ready (Windows' trusted certificate authorities), so it
    /// didn't connect at all rather than connect without it.
    /// </summary>
    public static string TrustedListUnavailable(DestinationSettingsSnapshot destination) =>
        $"Couldn't make a secure connection to {destination.DisplayName}, so your stream key wasn't sent. Stream Studio keeps trying. If this doesn't clear up in a minute, close Stream Studio and open it again.";

    /// <summary>The secure connection broke down for a reason other than the server's certificate.</summary>
    public static string SecureConnectionTrouble(DestinationSettingsSnapshot destination) =>
        $"Couldn't make a secure connection to {destination.DisplayName}. Check {destination.DisplayName}'s server address under Advanced on Go Live, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.";

    /// <summary>FFmpeg's line saying it refused the server's certificate, if any.</summary>
    public static string? FindSecureProblem(IReadOnlyList<string> lines) => lines.LastOrDefault(IsSecureProblem);

    // GnuTLS in FFmpeg: "Peer certificate failed verification", "The certificate's owner does not match hostname …",
    // "Unable to verify peer certificate: …".
    private static bool IsSecureProblem(string line) => line.Contains("certificate", StringComparison.OrdinalIgnoreCase);

    // FFmpeg's secure-connection layer logs as "[tls @ …]": "Error in the pull function.", "A TLS fatal alert has been
    // received." … "Cannot open connection tls://…" comes from another layer and means the server couldn't be reached.
    private static bool IsTlsProblem(string line) => TlsLayer().IsMatch(line) || TlsWord().IsMatch(LogPrefix().Replace(line, string.Empty, 1));

    [GeneratedRegex(@"^\s*\[tls @", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TlsLayer();

    [GeneratedRegex(@"\bTLS\b(?!://)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TlsWord();

    [GeneratedRegex(@"^\s*\[[^\]]*\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LogPrefix();

    private static bool IsUnreachable(string lower) => lower.Contains("connection refused", StringComparison.Ordinal) || lower.Contains("cannot open connection", StringComparison.Ordinal) || lower.Contains("failed to resolve", StringComparison.Ordinal) || lower.Contains("timed out", StringComparison.Ordinal);
}

internal sealed record DestinationSettingsSnapshot(string Id, DestinationKind Kind, string DisplayName, bool Enabled, string ServerUrl, DestinationMode Mode, string? Key, string Fingerprint)
{
    public static DestinationSettingsSnapshot From(DestinationSettings settings, string? key, RelaySettings relay)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key ?? string.Empty)));
        var fingerprint = string.Join('|', settings.Enabled, settings.ServerUrl, settings.Mode, hash, relay.VerticalPreset, relay.Encoder);
        return new(settings.Id, settings.Kind, settings.DisplayName, settings.Enabled, settings.ServerUrl, settings.Mode, key, fingerprint);
    }
}



