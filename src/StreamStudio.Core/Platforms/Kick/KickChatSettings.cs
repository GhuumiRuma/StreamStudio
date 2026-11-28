using System.Text.Json;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.Kick;

public interface IKickChatSettings
{
    string? Endpoint { get; }
    bool IsConfigured { get; }
    event EventHandler? Changed;
    bool Save(string endpoint, string key);
    void Clear();
}

internal sealed record KickChatCredentials(string Endpoint, string Key)
{
    public override string ToString() => "Kick chat credentials";
}

internal sealed class KickChatSettings : IKickChatSettings, IDisposable
{
    private const string SecretName = "kick.chat.pairing";
    private readonly ISecretStore _secrets;
    private readonly ISecretRegistry _masker;

    public KickChatSettings(ISecretStore secrets, ISecretRegistry masker)
    {
        _secrets = secrets;
        _masker = masker;
        var saved = Read();
        _masker.Register(saved?.Key);
        _secrets.Changed += OnSecretChanged;
    }

    public string? Endpoint => Read()?.Endpoint;
    public bool IsConfigured => Read() is not null;
    public event EventHandler? Changed;

    public bool Save(string endpoint, string key)
    {
        if (!ValidEndpoint(endpoint, out var address) || string.IsNullOrWhiteSpace(key)
            || key.Length > 4096 || key.Any(char.IsControl)) return false;
        var cleanKey = key.Trim();
        _masker.Register(cleanKey);
        _secrets.Set(SecretName, JsonSerializer.Serialize(new KickChatCredentials(address!.AbsoluteUri, cleanKey)));
        return true;
    }

    public void Clear() => _secrets.Set(SecretName, null);

    internal KickChatCredentials? Read()
    {
        var json = _secrets.Get(SecretName);
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var value = JsonSerializer.Deserialize<KickChatCredentials>(json);
            return value is not null && ValidEndpoint(value.Endpoint, out _) && !string.IsNullOrWhiteSpace(value.Key)
                && value.Key.Length <= 4096 && !value.Key.Any(char.IsControl) ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool ValidEndpoint(string? value, out Uri? uri) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out uri)
        && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrWhiteSpace(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private void OnSecretChanged(object? sender, string name)
    {
        if (name == SecretName) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _secrets.Changed -= OnSecretChanged;
}
