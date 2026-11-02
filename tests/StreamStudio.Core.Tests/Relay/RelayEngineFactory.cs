using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Relay;

internal static class RelayEngineFactory
{
    public static RelayEngine Create(AppSettings settings)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-relay-engine-" + Guid.NewGuid().ToString("N"));
        return new RelayEngine(new FakeSettings(settings), new FakeSecrets(), new FakeTools(), new SecretMasker(), new SecretMasker(), AppPaths.ForRoot(root), TimeProvider.System, NullLogger<RelayEngine>.Instance);
    }

    private sealed class FakeSettings(AppSettings current) : ISettingsService
    {
        public AppSettings Current { get; private set; } = current;
        public string? LoadWarning => null;
        public event EventHandler? Changed;
        public AppSettings Update(Action<AppSettings> mutate)
        {
            mutate(Current);
            Changed?.Invoke(this, EventArgs.Empty);
            return Current;
        }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public string? LoadWarning => null;
        public event EventHandler<string>? Changed;
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public bool Has(string name) => _values.ContainsKey(name);
        public void Set(string name, string? value)
        {
            if (string.IsNullOrEmpty(value)) _values.Remove(name); else _values[name] = value;
            Changed?.Invoke(this, name);
        }
    }

    private sealed class FakeTools : IToolLocator
    {
        public string? MediaMtxPath => null;
        public string? FfmpegPath => null;
        public string? FfprobePath => null;
        public bool IsReady => false;
        public event EventHandler? Changed { add { } remove { } }
    }
}

