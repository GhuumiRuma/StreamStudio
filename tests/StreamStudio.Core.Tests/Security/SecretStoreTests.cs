using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Security;

public sealed class SecretStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-secrets-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void RoundTripsEncryptedSecretsAndRaisesChanged()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var registry = new Registry();
        var store = new SecretStore(paths, registry, NullLogger<SecretStore>.Instance);
        var changed = string.Empty;
        store.Changed += (_, name) => changed = name;
        store.Set("stream", "live_123456789_FAKEFAKEFAKE");
        Assert.Equal("stream", changed);
        Assert.Contains("live_123456789_FAKEFAKEFAKE", registry.Values);
        Assert.DoesNotContain("live_123456789_FAKEFAKEFAKE", File.ReadAllText(paths.SecretsFile));
        var loaded = new SecretStore(paths, registry, NullLogger<SecretStore>.Instance);
        Assert.Equal("live_123456789_FAKEFAKEFAKE", loaded.Get("stream"));
        loaded.Set("stream", null);
        Assert.False(loaded.Has("stream"));
    }

    [Fact]
    public void UnreadableSecretFileIsMovedAside()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        File.WriteAllText(paths.SecretsFile, "not encrypted");
        var store = new SecretStore(paths, new Registry(), NullLogger<SecretStore>.Instance);
        Assert.NotNull(store.LoadWarning);
        Assert.Contains(Directory.EnumerateFiles(paths.RoamingRoot), p => Path.GetFileName(p).StartsWith("secrets.dat.unreadable-", StringComparison.Ordinal));
    }

    private sealed class Registry : ISecretRegistry
    {
        public List<string?> Values { get; } = [];
        public void Register(string? secret) => Values.Add(secret);
    }
}
