using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;
using System.Text.Json;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Where the cloud library lives and which Microsoft sign-in it expects. These are addresses and IDs, not secrets.</summary>
public sealed record CloudAccount
{
    public const string SetupCodePrefix = "streamstudio-cloud-v1:";

    public int SchemaVersion { get; init; } = 1;
    public string TenantId { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ServiceAddress { get; init; } = "";

    public bool IsComplete => Problem(this) is null;

    /// <summary>A plain-words problem with the values, or null when they can be used.</summary>
    public static string? Problem(CloudAccount account)
    {
        if (!Guid.TryParseExact(account.TenantId.Trim(), "D", out _)) return "The directory ID should look like 11111111-2222-3333-4444-555555555555.";
        if (!Guid.TryParseExact(account.ClientId.Trim(), "D", out _)) return "The app ID should look like 11111111-2222-3333-4444-555555555555.";
        return AddressProblem(account.ServiceAddress);
    }

    private static string? AddressProblem(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return "The library address should start with https:// and have nothing after the name.";
        return null;
    }

    /// <summary>The trimmed library address when <paramref name="text"/> is a library address and nothing else, otherwise null.</summary>
    public static string? AddressOnly(string? text)
    {
        var address = text?.Trim() ?? "";
        if (address.Length is 0 or > 2048 || address.Any(char.IsWhiteSpace)) return null;
        return AddressProblem(address) is null ? address : null;
    }

    /// <summary>The one-line setup code for these details, the same code the Azure setup prints.</summary>
    public string ToSetupCode()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new SetupPayload(1, TenantId.Trim(), ClientId.Trim(), ServiceAddress.Trim()), StudioJson.Wire);
        return SetupCodePrefix + Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public Uri ServiceUri
    {
        get
        {
            var text = ServiceAddress.Trim();
            return new Uri(text.EndsWith('/') ? text : text + "/", UriKind.Absolute);
        }
    }

    /// <summary>Reads the one-line code printed by the Azure setup, or the older three-line output.</summary>
    public static bool TryFromSetupText(string? text, out CloudAccount account, out string? problem)
    {
        account = new CloudAccount();
        if (string.IsNullOrWhiteSpace(text))
        {
            problem = "Paste the whole setup code from the Azure setup.";
            return false;
        }

        var source = text.Trim();
        if (source.Length > 8192)
        {
            problem = "That setup code is too long. Copy only the Stream Studio setup code.";
            return false;
        }

        var prefix = source.IndexOf(SetupCodePrefix, StringComparison.Ordinal);
        if (prefix >= 0)
        {
            var start = prefix + SetupCodePrefix.Length;
            var end = start;
            while (end < source.Length && !char.IsWhiteSpace(source[end])) end++;
            return TryDecodeSetupCode(source[start..end], out account, out problem);
        }

        var tenant = LineValue(source, "Directory ID:");
        var client = LineValue(source, "App ID:");
        var address = LineValue(source, "Library address:");
        if (tenant is not null && client is not null && address is not null)
        {
            account = new CloudAccount { TenantId = tenant, ClientId = client, ServiceAddress = address };
            problem = Problem(account);
            return problem is null;
        }

        problem = "That doesn't look like a Stream Studio setup code. Copy the whole code from the Azure setup.";
        return false;
    }

    private static bool TryDecodeSetupCode(string encoded, out CloudAccount account, out string? problem)
    {
        account = new CloudAccount();
        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length > 4096)
            {
                problem = "That setup code is too long. Copy only the Stream Studio setup code.";
                return false;
            }

            var payload = JsonSerializer.Deserialize<SetupPayload>(bytes, StudioJson.Wire);
            if (payload?.Version != 1)
            {
                problem = "That setup code uses a version Stream Studio can't read. Make a new one with the current Azure setup.";
                return false;
            }

            account = new CloudAccount
            {
                TenantId = payload.TenantId ?? "",
                ClientId = payload.ClientId ?? "",
                ServiceAddress = payload.ServiceAddress ?? "",
            };
            problem = Problem(account);
            return problem is null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or NotSupportedException)
        {
            problem = "That setup code is incomplete or damaged. Copy the whole code from the Azure setup again.";
            return false;
        }
    }

    private static string? LineValue(string text, string label)
    {
        foreach (var line in text.Split('\n'))
        {
            var at = line.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) return line[(at + label.Length)..].Trim();
        }

        return null;
    }

    private sealed record SetupPayload(int Version, string? TenantId, string? ClientId, string? ServiceAddress);
}

public interface ICloudAccountStore
{
    CloudAccount Current { get; }

    event EventHandler? Changed;

    /// <summary>Saves the account, or returns a plain-words problem and saves nothing.</summary>
    string? Save(CloudAccount account);

    void Clear();
}

public sealed class CloudAccountStore : ICloudAccountStore
{
    private readonly string _path;
    private readonly Lock _gate = new();
    private CloudAccount _current;

    public CloudAccountStore(AppPaths paths, ILogger<CloudAccountStore> logger)
    {
        _path = paths.CloudAccountFile;
        _current = JsonFile.Load(_path, () => new CloudAccount(), 1, "cloud library account", logger).Value;
        if (!_current.IsComplete) _current = new CloudAccount();
    }

    public event EventHandler? Changed;

    public CloudAccount Current
    {
        get { lock (_gate) return _current; }
    }

    public string? Save(CloudAccount account)
    {
        if (CloudAccount.Problem(account) is { } problem) return problem;
        var clean = new CloudAccount { TenantId = account.TenantId.Trim(), ClientId = account.ClientId.Trim(), ServiceAddress = account.ServiceAddress.Trim() };
        try
        {
            lock (_gate)
            {
                JsonFile.Save(_path, clean);
                _current = clean;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The details couldn't be saved. Try again.";
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public void Clear()
    {
        try
        {
            lock (_gate)
            {
                JsonFile.Save(_path, new CloudAccount());
                _current = new CloudAccount();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public static class CloudLibraryLinks
{
    public const string SetupGuide = "https://github.com/GhuumiRuma/StreamStudio/blob/HEAD/MANUAL.md#keep-a-private-copy-in-your-own-cloud-library";
}
