using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamStudio.Core.Security;

internal sealed partial class SecretMasker : ISecretMasker
{
    private static readonly RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private readonly object _gate = new();
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);
    private volatile Matcher _matcher = Matcher.Empty;
    private int _version;
    private int _builtVersion;

    public void Register(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        secret = secret.Trim();
        lock (_gate)
        {
            if (_secrets.Add(secret))
            {
                _version++;
            }
        }
    }

    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var matcher = GetMatcher();
        return matcher.Mask(text);
    }

    private Matcher GetMatcher()
    {
        if (_builtVersion == _version)
        {
            return _matcher;
        }

        lock (_gate)
        {
            if (_builtVersion == _version)
            {
                return _matcher;
            }

            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var secret in _secrets)
            {
                AddSecretForms(values, secret);
            }

            _matcher = Matcher.Create(values.OrderByDescending(static v => v.Length).ToArray());
            _builtVersion = _version;
            return _matcher;
        }
    }

    private static void AddSecretForms(HashSet<string> values, string secret)
    {
        AddValue(values, secret);
        AddValue(values, Uri.EscapeDataString(secret));

        if (secret.IndexOfAny(['/', '?', '&', '=', ':']) < 0)
        {
            return;
        }

        if (Uri.TryCreate(secret, UriKind.Absolute, out var uri))
        {
            foreach (var segment in uri.Segments)
            {
                AddValue(values, segment.Trim('/'));
            }

            foreach (var pair in QueryHelpers.ParseQuery(uri.Query))
            {
                foreach (var queryValue in pair.Value)
                {
                    AddValue(values, queryValue);
                }
            }
        }
        else
        {
            var queryStart = secret.IndexOf('?');
            var path = queryStart >= 0 ? secret[..queryStart] : secret;
            foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddValue(values, segment);
            }

            if (queryStart >= 0)
            {
                foreach (var part in secret[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var equals = part.IndexOf('=');
                    AddValue(values, equals >= 0 ? part[(equals + 1)..] : part);
                }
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

    [GeneratedRegex(@"(?i)\b(pass|password|key|sign|token|auth|secret)=([^\s&\""'<>]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SecretQueryRegex();

    [GeneratedRegex(@"\blive_\d+_[A-Za-z0-9]+\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex TwitchKeyRegex();

    private sealed class Matcher
    {
        public static Matcher Empty { get; } = new(null);
        private readonly Regex? _exactRegex;

        private Matcher(Regex? exactRegex) => _exactRegex = exactRegex;

        public static Matcher Create(IReadOnlyList<string> values)
        {
            if (values.Count == 0)
            {
                return Empty;
            }

            var pattern = string.Join('|', values.Select(Regex.Escape));
            return new Matcher(new Regex(pattern, Options));
        }

        public string Mask(string text)
        {
            var masked = _exactRegex is null ? text : _exactRegex.Replace(text, "****");

            // It can only match "name=value"; most log lines have no '=' and skip it.
            if (masked.Contains('='))
            {
                masked = SecretQueryRegex().Replace(masked, static match => match.Groups[1].Value + "=****");
            }

            masked = TwitchKeyRegex().Replace(masked, "****");
            return masked;
        }
    }
}
