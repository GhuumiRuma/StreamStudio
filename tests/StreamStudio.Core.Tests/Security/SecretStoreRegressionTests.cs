using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Security;

public sealed class SecretStoreRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-secrets-reg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void LoadedValuesAreRegisteredAndRemoveWorks()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var firstRegistry = new OrderedRegistry();
        var store = new SecretStore(paths, firstRegistry, NullLogger<SecretStore>.Instance);
        store.Set("a", "stream-123?expire=1700000000&sign=fakefakefake");
        var registry = new OrderedRegistry();
        var loaded = new SecretStore(paths, registry, NullLogger<SecretStore>.Instance);
        Assert.Equal("stream-123?expire=1700000000&sign=fakefakefake", loaded.Get("a"));
        Assert.True(loaded.Has("a"));
        Assert.Contains("stream-123?expire=1700000000&sign=fakefakefake", registry.Values);
        loaded.Set("a", "");
        Assert.False(loaded.Has("a"));
    }

    [Fact]
    public void SetRegistersBeforeSaveAndSaveFailureDoesNotThrow()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        Directory.CreateDirectory(paths.SecretsFile);
        var registry = new OrderedRegistry();
        var store = new SecretStore(paths, registry, NullLogger<SecretStore>.Instance);
        store.Set("a", "live_123456789_FAKEFAKEFAKE");
        Assert.Equal("live_123456789_FAKEFAKEFAKE", registry.Values.Single());
        Assert.Equal("live_123456789_FAKEFAKEFAKE", store.Get("a"));
        Directory.Delete(paths.SecretsFile);
        store.Set("b", "stream-123?expire=1700000000&sign=fakefakefake");
        store.Dispose();
        Assert.True(File.Exists(paths.SecretsFile));
    }

    private sealed class OrderedRegistry : ISecretRegistry
    {
        public List<string> Values { get; } = [];
        public void Register(string? secret) { if (secret is not null) Values.Add(secret); }
    }
}
