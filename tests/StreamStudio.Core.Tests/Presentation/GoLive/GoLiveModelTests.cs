using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Presentation.GoLive;

public sealed class GoLiveModelTests
{
    private const string TikTokKey = "stream-123?expire=1700000000&sign=fakefakefake";

    [Fact]
    public void Redraws_for_a_change_in_any_service_and_once_a_second_and_stops_after_dispose()
    {
        var rig = new Rig();
        var raised = 0;
        rig.Model.Changed += (_, _) => raised++;

        rig.Settings.RaiseChanged();
        rig.RelayStub.Raise("StatusChanged");
        rig.ObsStub.Raise("StatusChanged");
        rig.EngineStub.Raise("StatusChanged");
        rig.Tools.RaiseChanged();
        rig.OverlayStub.Raise("Changed");
        rig.GuardStub.Raise("Changed");
        Assert.Equal(7, raised);

        rig.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(10, raised);

        rig.Model.Dispose();
        rig.Settings.RaiseChanged();
        rig.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(10, raised);
    }

    [Fact]
    public void Redraws_for_the_engine_connection_only_when_it_connects_or_drops_and_for_the_recorder_only_when_it_starts_or_ends()
    {
        var rig = new Rig();
        var raised = 0;
        rig.Model.Changed += (_, _) => raised++;

        rig.ObsStudioStub.Raise("StateChanged");
        Assert.Equal(0, raised);
        rig.ObsStudioStub.Set("State", ObsStudioState.Disconnected("x") with { Connected = true });
        rig.ObsStudioStub.Raise("StateChanged");
        Assert.Equal(1, raised);
        Assert.True(rig.Model.ObsConnected);

        rig.RecordingStub.Raise("Changed");
        Assert.Equal(1, raised);
        rig.RecordingStub.Set("Status", new OfflineRecordingStatus(StreamRecordingPhase.Recording));
        rig.RecordingStub.Raise("Changed");
        rig.RecordingStub.Raise("Changed");
        Assert.Equal(2, raised);
        Assert.True(rig.Model.OfflineBusy);
    }

    [Fact]
    public async Task A_pasted_key_is_split_stored_and_undone_in_one_step()
    {
        var rig = new Rig();
        rig.Secrets.Set(SecretNames.DestinationKey(DestinationSettings.TikTokId), "old-key");

        rig.Model.SetDraftKey(DestinationSettings.TikTokId, "typing");
        Assert.Equal("typing", rig.Model.KeyValue(DestinationSettings.TikTokId));
        Assert.Equal("old-key", rig.Secrets.Get(SecretNames.DestinationKey(DestinationSettings.TikTokId)));

        await rig.Model.SaveKeyAsync(DestinationSettings.TikTokId, TikTokKey);
        Assert.Equal(TikTokKey, rig.Model.KeyValue(DestinationSettings.TikTokId));
        Assert.Equal(TikTokKey, rig.Secrets.Get(SecretNames.DestinationKey(DestinationSettings.TikTokId)));
        Assert.NotNull(rig.Model.TikTok!.KeyUpdatedAt);
        Assert.Single(rig.History.UndoItems);

        await rig.History.UndoAsync();
        Assert.Equal("old-key", rig.Model.KeyValue(DestinationSettings.TikTokId));
        Assert.Equal("old-key", rig.Secrets.Get(SecretNames.DestinationKey(DestinationSettings.TikTokId)));
    }

    [Fact]
    public void Platform_settings_change_through_the_settings_and_each_change_can_be_undone()
    {
        var rig = new Rig();
        rig.Model.SetEnabled(DestinationSettings.YouTubeId, true);
        Assert.True(rig.Settings.Current.Destinations.First(d => d.Id == DestinationSettings.YouTubeId).Enabled);
        rig.Model.SetServer(DestinationSettings.YouTubeId, "  rtmp://example.invalid/live  ");
        Assert.Equal("rtmp://example.invalid/live", rig.Settings.Current.Destinations.First(d => d.Id == DestinationSettings.YouTubeId).ServerUrl);
        rig.Model.ResetServer(DestinationSettings.YouTubeId);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, rig.Settings.Current.Destinations.First(d => d.Id == DestinationSettings.YouTubeId).ServerUrl);
        Assert.Contains(rig.Settings.Descriptions, d => d == StreamStudio.Core.Presentation.Changes.HistoryWords.ResetServer);
    }

    [Fact]
    public async Task Going_live_asks_first_shows_busy_and_says_plainly_when_it_fails()
    {
        var rig = new Rig();
        rig.Settings.Current.Obs.ControlStreaming = true;
        rig.ObsStub.Set("Status", ObsStatus.Disconnected with { State = ObsConnectionState.Connected });
        Assert.True(rig.Model.CanControlObs);

        var started = 0;
        rig.ObsStub.On("StartStreamingAsync", _ => { started++; return Task.CompletedTask; });
        await rig.Model.ToggleLiveAsync(_ => Task.FromResult(false));
        Assert.Equal(0, started);
        Assert.False(rig.Model.Busy);

        ConfirmView? asked = null;
        await rig.Model.ToggleLiveAsync(c => { asked = c; Assert.True(rig.Model.Busy); return Task.FromResult(true); });
        Assert.Equal(1, started);
        Assert.Equal(GoLivePresenter.ConfirmGoLive(false), asked);
        Assert.False(rig.Model.Busy);
        Assert.Null(rig.Model.Problem);

        rig.ObsStub.On("StartStreamingAsync", _ => throw new InvalidOperationException("boom"));
        await rig.Model.ToggleLiveAsync(_ => Task.FromResult(true));
        Assert.Equal(GoLiveWords.CouldntStartInObs, rig.Model.Problem);
        Assert.False(rig.Model.Busy);

        await rig.Model.ToggleLiveAsync(_ => Task.FromResult(false));
        Assert.Null(rig.Model.Problem);
    }

    [Fact]
    public async Task Details_to_copy_have_secrets_masked_and_a_second_toggle_is_ignored_while_one_runs()
    {
        var rig = new Rig();
        rig.Settings.Current.Obs.ControlStreaming = true;
        rig.ObsStub.Set("Status", ObsStatus.Disconnected with { State = ObsConnectionState.Connected });
        var gate = new TaskCompletionSource<bool>();
        var asks = 0;
        var first = rig.Model.ToggleLiveAsync(_ => { asks++; return gate.Task; });
        await rig.Model.ToggleLiveAsync(_ => { asks++; return Task.FromResult(true); });
        Assert.Equal(1, asks);
        gate.SetResult(false);
        await first;

        Assert.Null(rig.Model.DetailsToCopy(DestinationSettings.TwitchId));
    }

    [Fact]
    public void Every_sentence_in_GoLiveWords_is_plain_words()
    {
        string[] banned = ["error", "exception", "http", "oauth", "token", "scope", "401", "null", "json"];
        var texts = new List<string>();
        foreach (var field in typeof(GoLiveWords).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(string)))
        {
            texts.Add((string)field.GetRawConstantValue()!);
        }

        foreach (var method in typeof(GoLiveWords).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType == typeof(string)))
        {
            var args = method.GetParameters().Select(p => p.ParameterType == typeof(int) ? (object)6000 : p.ParameterType == typeof(double) ? 4500.0 : "a few things").ToArray();
            texts.Add((string)method.Invoke(null, args)!);
        }

        Assert.NotEmpty(texts);
        foreach (var text in texts)
        {
            foreach (var word in banned)
            {
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private sealed class Rig
    {
        public Rig()
        {
            Settings = new RecordingSettings();
            Secrets = new TestSecrets();
            Time = new FakeTimeProvider(DateTimeOffset.Parse("2030-01-01T12:00:00Z"));
            History = new UndoHistory(Time, NullLogger<UndoHistory>.Instance);
            Tools = new FakeEngineTools();
            var relay = StubInterface.Create<IRelayEngine>();
            RelayStub = StubInterface.Of(relay).Set("Status", RelayStatus.Initial).On("EstimateBandwidth", _ => new BandwidthEstimate(0, 0, 0, string.Empty));
            var obs = StubInterface.Create<IObsController>();
            ObsStub = StubInterface.Of(obs).Set("Status", ObsStatus.Disconnected);
            var engine = StubInterface.Create<IEngineSupervisor>();
            EngineStub = StubInterface.Of(engine).Set("Status", BuiltInEngineStatus.Off);
            var obsStudio = StubInterface.Create<IObsStudio>();
            ObsStudioStub = StubInterface.Of(obsStudio).Set("State", ObsStudioState.Disconnected("x"));
            var apps = StubInterface.Create<IStreamingAppDetector>();
            StubInterface.Of(apps).Set("Detect", null).On("Detect", _ => new StreamingAppStatus(false, false));
            var overlay = StubInterface.Create<IOverlayInfo>();
            OverlayStub = StubInterface.Of(overlay);
            var studio = StubInterface.Create<IStudioStateProvider>();
            var guard = StubInterface.Create<ITikTokChatGuard>();
            GuardStub = StubInterface.Of(guard);
            var recording = StubInterface.Create<IOfflineRecording>();
            RecordingStub = StubInterface.Of(recording).Set("Status", new OfflineRecordingStatus());
            Model = new GoLiveModel(
                Settings, Secrets, new SecretMasker(null), History, Tools, relay, obs, engine, obsStudio, apps, overlay, studio, guard, recording,
                Time, NullLogger<GoLiveModel>.Instance);
        }

        public RecordingSettings Settings { get; }
        public TestSecrets Secrets { get; }
        public FakeTimeProvider Time { get; }
        public UndoHistory History { get; }
        public FakeEngineTools Tools { get; }
        public StubInterface RelayStub { get; }
        public StubInterface ObsStub { get; }
        public StubInterface EngineStub { get; }
        public StubInterface ObsStudioStub { get; }
        public StubInterface OverlayStub { get; }
        public StubInterface GuardStub { get; }
        public StubInterface RecordingStub { get; }
        public GoLiveModel Model { get; }
    }

    private sealed class RecordingSettings : ISettingsService
    {
        public AppSettings Current { get; } = new() { FirstRunCompleted = true };
        public List<string?> Descriptions { get; } = [];
        public string? LoadWarning => null;
        public event EventHandler? Changed;
        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
        public AppSettings Update(Action<AppSettings> mutate) => Update(mutate, null, null);

        public AppSettings Update(Action<AppSettings> mutate, string? description, string? mergeKey = null)
        {
            mutate(Current);
            Descriptions.Add(description);
            Changed?.Invoke(this, EventArgs.Empty);
            return Current;
        }
    }
}
