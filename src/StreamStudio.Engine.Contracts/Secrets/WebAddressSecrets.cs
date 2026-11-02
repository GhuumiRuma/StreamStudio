using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StreamStudio.Engine.Contracts.Secrets;

/// <summary>
/// Keeps private web addresses (a Streamlabs widget's link carries her account token) out of plain text in the
/// engine's scenes.json, logs and screens.
/// </summary>
public static partial class WebAddressSecrets
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StreamStudio.WebAddressSecrets.v1");

    private static readonly HashSet<string> SecretQueryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "key", "secret", "auth", "access_token", "api_key", "apikey", "client_secret", "signature", "sign",
    };

    /// <summary>
    /// The collection with every private web address protected for this Windows user, ready to write to scenes.json.
    /// Changes <paramref name="collection"/> in place and returns it.
    /// </summary>
    public static JsonObject ProtectCollection(JsonObject collection)
    {
        foreach (var settings in BrowserSettings(collection))
        {
            ProtectSettings(settings);
        }

        return collection;
    }

    /// <summary>
    /// The collection with every protected web address turned back into the real address, for in-memory use only.
    /// Changes <paramref name="collection"/> in place and returns it.
    /// </summary>
    public static JsonObject RevealCollection(JsonObject collection)
    {
        foreach (var settings in BrowserSettings(collection))
        {
            RevealSettings(settings);
        }

        return collection;
    }

    public static bool IsPrivateUrl(string? url) => Classify(url).Private;

    public static string LabelForUrl(string? url) => Classify(url).Label;

    /// <summary>True for a Streamlabs chat box page, whatever its token.</summary>
    public static bool IsStreamlabsChatBox(string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsStreamlabsHost(uri.Host)
        && StreamlabsWidget(uri.AbsolutePath.ToLowerInvariant()) == "chat-box";

    public static JsonObject ProtectSettings(JsonObject settings)
    {
        if (ReadBool(settings, "is_local_file") == true)
        {
            return settings;
        }

        if (ReadString(settings, "ss_secret_url") is { Length: > 0 })
        {
            settings["url"] = string.Empty;
            settings["ss_url_private"] = true;
            settings["ss_url_label"] ??= "Private web page";
            return settings;
        }

        var url = ReadString(settings, "url");
        var classification = Classify(url);
        if (!classification.Private || string.IsNullOrWhiteSpace(url))
        {
            return settings;
        }

        settings["ss_secret_url"] = Protect(url);
        settings["url"] = string.Empty;
        settings["ss_url_label"] = classification.Label;
        settings["ss_url_private"] = true;
        settings.Remove("ss_url_error");
        return settings;
    }

    public static JsonObject RevealSettings(JsonObject settings)
    {
        if (ReadString(settings, "ss_secret_url") is not { Length: > 0 } secret)
        {
            return settings;
        }

        settings["ss_url_private"] = true;
        settings["ss_url_label"] ??= "Private web page";
        try
        {
            var url = Unprotect(secret);
            settings["url"] = url;
            settings["ss_url_label"] = Classify(url).Label;
            settings.Remove("ss_url_error");
        }
        catch (CryptographicException)
        {
            settings["url"] = string.Empty;
            settings["ss_url_error"] = "This widget's private link couldn't be read on this PC. Paste the link again from your Streamlabs dashboard.";
        }
        catch (FormatException)
        {
            settings["url"] = string.Empty;
            settings["ss_url_error"] = "This widget's private link couldn't be read on this PC. Paste the link again from your Streamlabs dashboard.";
        }

        return settings;
    }

    public static JsonObject HidePrivateSettingsForApp(JsonObject settings)
    {
        var result = (JsonObject)settings.DeepClone();
        if (ReadBool(result, "is_local_file") == true)
        {
            return result;
        }

        var protectedLabel = ReadString(result, "ss_url_label");
        if (ReadString(result, "ss_secret_url") is { Length: > 0 } || ReadBool(result, "ss_url_private") == true)
        {
            result["url"] = string.Empty;
            result["ss_url_private"] = true;
            result["ss_url_label"] = string.IsNullOrWhiteSpace(protectedLabel) ? "Private web page" : protectedLabel;
            result.Remove("ss_secret_url");
            return result;
        }

        var url = ReadString(result, "url");
        var classification = Classify(url);
        if (classification.Private)
        {
            result["url"] = string.Empty;
            result["ss_url_private"] = true;
            result["ss_url_label"] = classification.Label;
        }

        result.Remove("ss_secret_url");
        return result;
    }

    public static void RegisterPrivateUrls(JsonObject collection, Action<string> register)
    {
        foreach (var settings in BrowserSettings(collection))
        {
            var url = ReadString(settings, "url");
            if (Classify(url).Private && !string.IsNullOrWhiteSpace(url))
            {
                register(url);
            }
        }
    }

    private static IEnumerable<JsonObject> BrowserSettings(JsonObject collection)
    {
        foreach (var source in Sources(collection))
        {
            var kind = ReadString(source, "id") ?? ReadString(source, "versioned_id");
            if (!string.Equals(Unversioned(kind), "browser_source", StringComparison.Ordinal))
            {
                continue;
            }

            if (source["settings"] is JsonObject settings)
            {
                yield return settings;
            }
        }
    }

    private static IEnumerable<JsonObject> Sources(JsonObject root)
    {
        foreach (var key in new[] { "sources", "groups" })
        {
            if (root[key] is not JsonArray array)
            {
                continue;
            }

            foreach (var node in array)
            {
                if (node is JsonObject source)
                {
                    yield return source;
                }
            }
        }

        foreach (var key in new[] { "DesktopAudioDevice1", "DesktopAudioDevice2", "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4" })
        {
            if (root[key] is JsonObject source)
            {
                yield return source;
            }
        }
    }

    private static string Protect(string text)
    {
#pragma warning disable CA1416
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser));
#pragma warning restore CA1416
    }

    private static string Unprotect(string text)
    {
#pragma warning disable CA1416
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Entropy, DataProtectionScope.CurrentUser));
#pragma warning restore CA1416
    }

    private static (bool Private, string Label) Classify(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return (false, "Private web page");
        }

        if (uri.IsLoopback || string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Private web page");
        }

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.ToLowerInvariant();
        var streamElements = host == "streamelements.com" || host.EndsWith(".streamelements.com", StringComparison.Ordinal);
        if (IsStreamlabsHost(host))
        {
            return (true, StreamlabsLabel(StreamlabsWidget(path)));
        }

        if (streamElements)
        {
            return (true, "StreamElements overlay");
        }

        if (IsKnownWidgetPath(path))
        {
            return (true, "Private web page");
        }

        foreach (var name in QueryNames(uri.Query))
        {
            if (SecretQueryNames.Contains(name) || name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) || name.Contains("auth", StringComparison.OrdinalIgnoreCase))
            {
                return (true, "Private web page");
            }
        }

        foreach (var segment in uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TokenSegmentRegex().IsMatch(Uri.UnescapeDataString(segment)))
            {
                return (true, "Private web page");
            }
        }

        return (false, "Private web page");
    }

    private static bool IsStreamlabsHost(string host)
    {
        host = host.ToLowerInvariant();
        return host == "streamlabs.com" || host.EndsWith(".streamlabs.com", StringComparison.Ordinal);
    }

    // Streamlabs widget pages are /alert-box/v3/<token> or /widgets/<widget>[/v1/<token>][?token=...]; the widget's own
    // path segment names it (the token never does, even if its letters happen to spell a widget word).
    private static string StreamlabsWidget(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length switch
        {
            0 => string.Empty,
            > 1 when segments[0] == "widgets" => segments[1],
            _ => segments[0],
        };
    }

    private static string StreamlabsLabel(string widget)
    {
        return widget switch
        {
            "alert-box" => "Streamlabs alert box",
            "chat-box" => "Streamlabs chat box",
            "chat-highlight" => "Streamlabs chat highlight",
            "media" or "media-share" => "Streamlabs media share",
            "poll" => "Streamlabs poll",
            "emote-wall" => "Streamlabs emote wall",
            "viewer-count" => "Streamlabs viewer count",
            "donation-goal" => "Streamlabs donation goal",
            "follower-goal" => "Streamlabs follower goal",
            "sub-goal" => "Streamlabs sub goal",
            "bit-goal" => "Streamlabs bits goal",
            "stars-goal" => "Streamlabs stars goal",
            "supporter-goal" => "Streamlabs supporter goal",
            "donation-ticker" => "Streamlabs donation ticker",
            "event-list" => "Streamlabs event list",
            "tip-jar" => "Streamlabs tip jar",
            "streamboss" => "Streamlabs stream boss",
            "end-credits" => "Streamlabs end credits",
            "wheel" => "Streamlabs spin wheel",
            "sponsor-banner" => "Streamlabs sponsor banner",
            "game-widget" => "Streamlabs game widget",
            "custom-widget" => "Streamlabs custom widget",
            _ when widget.EndsWith("goal", StringComparison.Ordinal) => "Streamlabs goal",
            _ => "Streamlabs widget",
        };
    }

    private static bool IsKnownWidgetPath(string path) => path.Contains("/widgets/", StringComparison.Ordinal) || path.StartsWith("/alert-box/", StringComparison.Ordinal);

    private static IEnumerable<string> QueryNames(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            yield break;
        }

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            yield return Uri.UnescapeDataString(equals >= 0 ? part[..equals] : part);
        }
    }

    private static string? ReadString(JsonObject? obj, string name) =>
        obj?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static bool? ReadBool(JsonObject? obj, string name) => obj?[name] is JsonValue value ? value.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    } : null;

    private static string? Unversioned(string? kind)
    {
        if (kind is null) return null;
        var index = kind.LastIndexOf("_v", StringComparison.Ordinal);
        return index > 0 && kind[(index + 2)..].All(char.IsDigit) ? kind[..index] : kind;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{20,}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenSegmentRegex();
}
