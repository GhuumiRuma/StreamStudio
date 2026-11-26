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

    [Fact]
    public void A_secrets_file_held_open_for_a_moment_is_still_read()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        new SecretStore(paths, new OrderedRegistry(), NullLogger<SecretStore>.Instance).Set("a", "stream-123?expire=1700000000&sign=fakefakefake");
        var held = new FileStream(paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        // Its own thread, so a busy thread pool can't hold the file past the store's last try.
        var release = new Thread(() =>
        {
            Thread.Sleep(100);
            held.Dispose();
        });
        release.Start();

        var loaded = new SecretStore(paths, new OrderedRegistry(), NullLogger<SecretStore>.Instance);
        release.Join();

        Assert.Null(loaded.LoadWarning);
        Assert.Equal("stream-123?expire=1700000000&sign=fakefakefake", loaded.Get("a"));
    }

    [Fact]
    public void A_secrets_file_that_stays_locked_is_tried_five_times_before_saying_so()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        new SecretStore(paths, new OrderedRegistry(), NullLogger<SecretStore>.Instance).Set("a", "stream-123?expire=1700000000&sign=fakefakefake");
        using var held = new FileStream(paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var loaded = new SecretStore(paths, new OrderedRegistry(), NullLogger<SecretStore>.Instance);

        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(700), $"It gave up after {clock.Elapsed.TotalMilliseconds} ms.");
        Assert.Equal("Stream Studio couldn't read your saved stream keys. Please try again in a moment.", loaded.LoadWarning);
        Assert.Null(loaded.Get("a"));
    }

    private sealed class OrderedRegistry : ISecretRegistry
    {
        public List<string> Values { get; } = [];
        public void Register(string? secret) { if (secret is not null) Values.Add(secret); }
    }
}
