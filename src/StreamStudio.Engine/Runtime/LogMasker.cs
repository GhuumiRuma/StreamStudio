using System.Text.RegularExpressions;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// Hides stream keys and passwords in engine log lines. Mirrors StreamStudio.Core's SecretMasker: registered
/// secrets (and their URL-encoded, path and query forms) are replaced with <c>****</c>, as are <c>key=</c>,
/// <c>pass=</c>-style query values and Twitch stream keys, wherever they appear.
/// </summary>
internal sealed partial class LogMasker
{
    private readonly object _gate = new();
    private string[] _values = [];

    public void Register(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        secret = secret.Trim();
        var forms = new HashSet<string>(StringComparer.Ordinal);
        AddSecretForms(forms, secret);
        lock (_gate)
        {
            forms.UnionWith(_values);
            _values = [.. forms.OrderByDescending(static v => v.Length)];
        }
    }

    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var masked = text;
        foreach (var value in Volatile.Read(ref _values))
        {
            if (masked.Contains(value, StringComparison.OrdinalIgnoreCase))
            {
                masked = masked.Replace(value, "****", StringComparison.OrdinalIgnoreCase);
            }
        }

        masked = SecretQueryRegex().Replace(masked, static match => match.Groups[1].Value + "=****");
        masked = TwitchKeyRegex().Replace(masked, "****");
        return ProfileFolder is null ? masked : masked.Replace(ProfileFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase).Replace(ProfileFolder.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The Windows profile folder, whose name is a user name, so it never reaches a log file.</summary>
    private static readonly string? ProfileFolder = ReadProfileFolder();

    private static string? ReadProfileFolder()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        return folder.Length < 4 ? null : folder;
    }

    private static void AddSecretForms(HashSet<string> values, string secret)
    {
        AddValue(values, secret);
        AddValue(values, Uri.EscapeDataString(secret));

        if (secret.IndexOfAny(['/', '?', '&', '=', ':']) < 0)
        {
            return;
        }

        var queryStart = secret.IndexOf('?');
        var path = queryStart >= 0 ? secret[..queryStart] : secret;
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            path = uri.AbsolutePath;
        }

        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            AddValue(values, segment);
        }

        if (queryStart >= 0)
        {
            foreach (var part in secret[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var equals = part.IndexOf('=');
                var value = equals >= 0 ? part[(equals + 1)..] : part;
                AddValue(values, value);
                AddValue(values, Uri.UnescapeDataString(value));
            }
        }
    }

    private static void AddValue(HashSet<string> values, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Length >= 6)
        {
            values.Add(value);
        }
    }

    [GeneratedRegex(@"(?i)\b(pass|password|key|sign|token|auth|secret)=([^\s&\""'<>]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SecretQueryRegex();

    [GeneratedRegex(@"\blive_\d+_[A-Za-z0-9]+\b", RegexOptions.CultureInvariant)]
    private static partial Regex TwitchKeyRegex();
}
