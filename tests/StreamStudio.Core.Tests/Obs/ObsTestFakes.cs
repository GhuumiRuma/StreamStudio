#pragma warning disable CS0067
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>Settings in memory with OBS on this PC at <paramref name="port"/>, after the first run.</summary>
internal sealed class TestSettings(int port = 0)
    : InMemorySettings(new AppSettings { FirstRunCompleted = true, Obs = new ObsSettings { Host = "127.0.0.1", Port = port } });

internal sealed class TestSecrets : ISecretStore
{
    private readonly Dictionary<string, string> _values = [];
    public string? LoadWarning => null;
    public event EventHandler<string>? Changed;
    public string? Get(string name) => _values.GetValueOrDefault(name);
    public bool Has(string name) => _values.ContainsKey(name);
    public void Set(string name, string? value) { if (string.IsNullOrEmpty(value)) _values.Remove(name); else _values[name] = value; Changed?.Invoke(this, name); }
}

internal sealed class TestRelay : IRelayEngine
{
    public const string StreamKey = "stream-123?expire=1700000000&sign=fakefakefake";
    public RelayStatus Status { get; set; } = RelayStatus.Initial;
    public DateTimeOffset? LiveSince => Status.LiveSince;
    public event EventHandler? StatusChanged;
    public event EventHandler? Changed;
    public string ObsServerUrl => "rtmp://127.0.0.1:1935";
    public string ObsStreamKey => StreamKey;

    /// <summary>"Allow OBS on another PC" as the relay reports it (off unless a test turns it on).</summary>
    public LanIngestStatus LanStatus { get; set; } = LanIngestStatus.Off;
    public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty);
    public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
}

internal sealed class TestOverlay : IOverlayInfo
{
    public string OverlayUrl { get; set; } = "http://127.0.0.1:17645/overlay?token=fake";
    public int Port => 17645;
    public bool PortChanged => false;
    public int ObsClientCount => 0;
    public int BrowserClientCount => 0;
    public event EventHandler? Changed;
    public void ResetOverlayLink() { }
}

internal sealed class TestVisibility(bool visible = true) : IAppVisibility
{
    public bool IsVisible { get; private set; } = visible;
    public event EventHandler? Changed;
    public void SetVisible(bool visible) { IsVisible = visible; Changed?.Invoke(this, EventArgs.Empty); }
}

/// <summary>
/// OBS's process, for services that change OBS's files. <see cref="RunWithObsClosedAsync"/> behaves like the real one:
/// it refuses when OBS mustn't close, turns file errors into a failure, and opens OBS again either way.
/// </summary>
internal sealed class TestObsProcess(string? configFolder) : IObsProcess
{
    public ObsProcessStatus Status { get; set; } = ObsProcessStatus.Unknown with { State = ObsProcessState.Running };
    public event EventHandler? StatusChanged;

    /// <summary>Why OBS mustn't close (it's streaming…), or null.</summary>
    public string? WhyNotSafe { get; set; }

    /// <summary>OBS wouldn't close (the work doesn't run).</summary>
    public ObsActionResult? CloseFailure { get; set; }

    /// <summary>OBS didn't open again after the work ran (the real one adds this to the work's message).</summary>
    public string? ReopenFailure { get; set; }

    /// <summary>Runs while OBS is closed, before the work (to change OBS's files the way something else would).</summary>
    public Action? WhileClosed { get; set; }

    /// <summary>Runs when OBS "opens again" (to make the fake OBS read its changed files).</summary>
    public Action? AfterReopen { get; set; }

    public int ClosedRuns { get; private set; }

    public ObsProcessStatus Refresh() => Status;
    public string? FindConfigFolder() => configFolder;
    public Task<ObsActionResult> StartAsync(bool minimized = true, CancellationToken cancellationToken = default) => Task.FromResult(ObsActionResult.Success("OBS is open."));
    public Task<ObsActionResult> ShowAsync(CancellationToken cancellationToken = default) => Task.FromResult(ObsActionResult.Success("OBS is on screen."));
    public Task<ObsActionResult> RestartAsync(CancellationToken cancellationToken = default) => Task.FromResult(ObsActionResult.Success("OBS opened again."));
    public Task<string?> WhyNotSafeToCloseAsync(CancellationToken cancellationToken = default) => Task.FromResult(WhyNotSafe);

    public async Task<ObsActionResult> RunWithObsClosedAsync(Func<CancellationToken, Task<string>> work, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (WhyNotSafe is { } reason) return ObsActionResult.Failure(reason);
        if (CloseFailure is { } closeFailure) return closeFailure;
        progress?.Report("Closing OBS…");
        ClosedRuns++;
        WhileClosed?.Invoke();
        string message;
        ObsActionResult? failed = null;
        try
        {
            progress?.Report("Changing OBS's settings…");
            message = await work(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            message = string.Empty;
            failed = ObsActionResult.Failure(ex.Message);
        }

        progress?.Report("Opening OBS again…");
        AfterReopen?.Invoke();
        if (ReopenFailure is { } reopen) return failed ?? ObsActionResult.Failure(message + " " + reopen);
        return failed ?? ObsActionResult.Success(message);
    }
}

internal static class ObsTestFactory
{
    /// <summary>
    /// How long a test lets a connection to a fake OBS take. The app's 5 seconds is plenty on a PC at rest, but CI's two
    /// cores start every test project at once, and there a connection to a fake OBS on this PC has taken longer than that
    /// to get going; the controller then rightly said OBS wasn't running, and the test failed. A test that checks giving
    /// up sets its own.
    /// </summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(1);

    public static ObsController Controller(int port, TestSettings? settings = null, TestSecrets? secrets = null, ObsWebSocketOptions? options = null, TestRelay? relay = null) =>
        new(settings ?? new TestSettings(port), secrets ?? new TestSecrets(), relay ?? new TestRelay(), new TestOverlay(), NullLogger<ObsController>.Instance, options ?? new ObsWebSocketOptions { ConnectTimeout = ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1) });

    public static async Task<ObsController> ConnectedControllerAsync(FakeObsServer server, TestSettings? settings = null)
    {
        var controller = Controller(server.Port, settings);
        var status = await controller.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ObsConnectionState.Connected, status.State);
        return controller;
    }
}
