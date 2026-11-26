#pragma warning disable CS0067
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Presentation.Obs;

public sealed class TwitchFixModelTests
{
    [Fact]
    public void Shows_the_fix_only_while_an_old_sign_in_is_there_and_follows_changes_in_the_program_and_relay()
    {
        var rig = new Rig(stale: false);
        Assert.Null(rig.Model.State.View);
        var raised = 0;
        rig.Model.Changed += (_, _) => raised++;

        rig.Profile.Info = rig.Profile.Info with { StaleTwitchSignIn = true };
        rig.Profile.Raise();
        Assert.Null(rig.Model.State.View!.DisabledReason);
        Assert.Equal(1, raised);

        rig.Relay.Status = RelayStatus.Initial with { Phase = RelayPhase.Live };
        rig.Relay.Raise();
        Assert.NotNull(rig.Model.State.View!.DisabledReason);
        Assert.Equal(2, raised);

        rig.Relay.Raise();
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Fixing_asks_first_then_shows_progress_and_the_result()
    {
        var rig = new Rig(stale: true);
        ConfirmView? asked = null;
        await rig.Model.FixAsync(c => { asked = c; return Task.FromResult(false); });
        Assert.NotNull(asked);
        Assert.EndsWith("Your stream key, scenes and sources aren't touched.", asked!.Message, StringComparison.Ordinal);
        Assert.Equal(0, rig.Profile.Fixes);
        Assert.False(rig.Model.State.Working);

        var gate = new TaskCompletionSource();
        rig.Profile.Work = async progress =>
        {
            progress!.Report("Closing OBS…");
            await gate.Task;
            rig.Profile.Info = rig.Profile.Info with { StaleTwitchSignIn = false };
            return ObsActionResult.Success("Fixed.");
        };
        var fix = rig.Model.FixAsync(_ => Task.FromResult(true));
        Assert.True(rig.Model.State.Working);
        Assert.NotNull(rig.Model.State.Progress);
        Assert.Null(rig.Model.State.Message);
        gate.SetResult();
        await fix;
        var state = rig.Model.State;
        Assert.False(state.Working);
        Assert.Null(state.Progress);
        Assert.True(state.MessageOk);
        Assert.Equal("Fixed.", state.Message);
        Assert.Null(state.View);

        rig.Model.DismissMessage();
        Assert.Null(rig.Model.State.Message);
    }

    [Fact]
    public async Task A_fix_that_throws_says_so_and_a_second_fix_is_ignored_while_one_runs()
    {
        var rig = new Rig(stale: true);
        var gate = new TaskCompletionSource();
        rig.Profile.Work = async _ => { await gate.Task; throw new InvalidOperationException("boom"); };
        var first = rig.Model.FixAsync(_ => Task.FromResult(true));
        await rig.Model.FixAsync(_ => Task.FromResult(true));
        Assert.Equal(1, rig.Profile.Fixes);
        gate.SetResult();
        await first;
        Assert.False(rig.Model.State.MessageOk);
        Assert.False(string.IsNullOrWhiteSpace(rig.Model.State.Message));
        Assert.False(rig.Model.State.Working);
    }

    [Fact]
    public void Not_now_lasts_for_the_whole_run_and_a_disposed_model_stops_listening()
    {
        var rig = new Rig(stale: true);
        Assert.False(rig.Model.Hidden);
        rig.Model.HideUntilRestart();
        Assert.True(new TwitchFixModel(rig.Profile, rig.Process, rig.Controller, rig.Relay, rig.Settings, rig.Offer, TimeProvider.System, NullLogger<TwitchFixModel>.Instance).Hidden);

        var raised = 0;
        rig.Model.Changed += (_, _) => raised++;
        rig.Model.Dispose();
        rig.Profile.Info = rig.Profile.Info with { StaleTwitchSignIn = false };
        rig.Profile.Raise();
        Assert.Equal(0, raised);
    }

    private sealed class Rig
    {
        public Rig(bool stale)
        {
            Profile = new FakeProfile { Info = new ObsProfileInfo(null, stale, null) };
            Process = new TestObsProcess(null) { Status = ObsProcessStatus.Unknown with { State = ObsProcessState.NotRunning } };
            Controller = new FakeController();
            Relay = new RaisingRelay();
            Settings = new TestSettings();
            Offer = new TwitchFixOffer();
            Model = new TwitchFixModel(Profile, Process, Controller, Relay, Settings, Offer, TimeProvider.System, NullLogger<TwitchFixModel>.Instance);
        }

        public FakeProfile Profile { get; }
        public TestObsProcess Process { get; }
        public FakeController Controller { get; }
        public RaisingRelay Relay { get; }
        public TestSettings Settings { get; }
        public TwitchFixOffer Offer { get; }
        public TwitchFixModel Model { get; }
    }

    private sealed class FakeProfile : IObsProfile
    {
        public ObsProfileInfo Info { get; set; } = ObsProfileInfo.Unknown;
        public int Fixes { get; private set; }
        public Func<IProgress<string>?, Task<ObsActionResult>> Work { get; set; } = _ => Task.FromResult(ObsActionResult.Success("Done."));
        public ObsProfileInfo Current => Info;
        public event EventHandler? Changed;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public Task<ObsProfileInfo> RefreshAsync(CancellationToken cancellationToken = default) => Task.FromResult(Info);
        public Task<ObsActionResult> FixTwitchSignInAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            Fixes++;
            return Work(progress);
        }
    }

    private sealed class RaisingRelay : IRelayEngine
    {
        private readonly TestRelay _inner = new();
        public RelayStatus Status { get => _inner.Status; set => _inner.Status = value; }
        public DateTimeOffset? LiveSince => _inner.LiveSince;
        public event EventHandler? StatusChanged;
        public event EventHandler? Changed;
        public void Raise() => StatusChanged?.Invoke(this, EventArgs.Empty);
        public string ObsServerUrl => _inner.ObsServerUrl;
        public string ObsStreamKey => _inner.ObsStreamKey;
        public LanIngestStatus LanStatus => _inner.LanStatus;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(StreamStudio.Core.Settings.AppSettings settings) => _inner.EstimateBandwidth(settings);
        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => _inner.DetectVerticalEncoderAsync(cancellationToken);
    }

    private sealed class FakeController : IObsController
    {
        public ObsStatus Status => ObsStatus.Disconnected;
        public bool HasBackup => false;
        public event EventHandler? StatusChanged;
        public Task<ObsStatus> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);
        public Task<ObsStatus> TestConnectionAsync(string host, int port, string? password, CancellationToken cancellationToken = default) => Task.FromResult(Status);
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task StartStreamingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopStreamingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ObsSetupResult> SetUpAsync(ObsSetupOptions options, IProgress<ObsSetupStep>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> RestoreBackupAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
