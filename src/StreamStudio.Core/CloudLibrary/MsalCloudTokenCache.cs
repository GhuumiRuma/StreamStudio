using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Client;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.CloudLibrary;

internal sealed class MsalCloudTokenCache(ISecretStore secrets, ILogger logger)
{
    internal const string SecretName = "cloud-library.msal";
    private const int MaxBytes = 1024 * 1024;
    private const int Version = 1;

    private readonly ISecretStore _secrets = secrets;
    private readonly ILogger _logger = logger;

    internal void Attach(ITokenCache cache, string appKey)
    {
        cache.SetBeforeAccess(args =>
        {
            if (Read(appKey) is not { } bytes) return;
            try
            {
                args.TokenCache.DeserializeMsalV3(bytes, shouldClearExistingCache: true);
            }
            catch (Exception ex) when (ex is MsalException or ArgumentException or JsonException)
            {
                Clear();
                _logger.LogWarning("The saved Microsoft sign-in cache was damaged, so it was removed.");
            }
        });
        cache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged) Write(appKey, args.TokenCache.SerializeMsalV3());
        });
    }

    internal byte[]? Read(string appKey)
    {
        var saved = _secrets.Get(SecretName);
        if (string.IsNullOrEmpty(saved)) return null;

        try
        {
            var state = JsonSerializer.Deserialize<SavedState>(saved);
            if (state is not { Version: Version } || string.IsNullOrWhiteSpace(state.AppKey)
                || string.IsNullOrWhiteSpace(state.Cache))
                throw new JsonException();

            if (!string.Equals(state.AppKey, appKey, StringComparison.Ordinal))
            {
                Clear();
                _logger.LogInformation("The saved Microsoft sign-in was for older cloud library details, so it was removed.");
                return null;
            }

            var bytes = Convert.FromBase64String(state.Cache);
            if (bytes.Length is 0 or > MaxBytes) throw new JsonException();
            return bytes;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            Clear();
            _logger.LogWarning("The saved Microsoft sign-in cache couldn't be read, so it was removed.");
            return null;
        }
    }

    internal void Write(string appKey, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is 0 or > MaxBytes)
        {
            Clear();
            _logger.LogWarning("The Microsoft sign-in cache was too large or empty, so it wasn't saved.");
            return;
        }

        _secrets.Set(SecretName, JsonSerializer.Serialize(
            new SavedState(Version, appKey, Convert.ToBase64String(bytes))));
    }

    internal void Clear() => _secrets.Set(SecretName, null);

    private sealed record SavedState(int Version, string AppKey, string Cache);
}
