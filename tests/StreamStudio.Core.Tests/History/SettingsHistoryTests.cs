using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.History;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.History;

/// <summary>The Settings page, shortcuts and destinations: each choice is one entry, and choices that restart things wait for the stream to end.</summary>
public sealed class SettingsHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-history-" + Guid.NewGuid().ToString("N"));
    private readonly UndoHistory _history;
    private readonly SettingsService _settings;
    private bool _live;
    private readonly FakeOfflineRecording _recording = new();
    private readonly StudioActivity _activity;

    public SettingsHistoryTests()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        _history = new UndoHistory(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);
        _activity = new StudioActivity(new ServiceCollection().AddSingleton<IOfflineRecording>(_recording).BuildServiceProvider());
        _settings = new SettingsService(paths, NullLogger<SettingsService>.Instance, _history, () => _live ? StudioBusy.Streaming : _activity.Busy);
    }

    public void Dispose()
    {
        _history.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task A_bitrate_preset_encoder_and_recording_choice_each_undo_and_redo()
    {
        _settings.Update(s => s.Relay.ObsVideoBitrateKbps = 4000, HistoryWords.ChangedVideoQuality);
        _settings.Update(s => s.Relay.Encoder = EncoderPreference.X264, HistoryWords.ChangedEncoder);
        _settings.Update(s => s.Relay.VerticalPreset = VerticalPreset.Light, HistoryWords.ChangedVerticalLook);
        var before = new RelaySettings();

        await _history.UndoAsync(TestContext.Current.CancellationToken);
        await _history.UndoAsync(TestContext.Current.CancellationToken);
        await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before.ObsVideoBitrateKbps, _settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Equal(before.Encoder, _settings.Current.Relay.Encoder);
        Assert.Equal(before.VerticalPreset, _settings.Current.Relay.VerticalPreset);

        await _history.RedoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4000, _settings.Current.Relay.ObsVideoBitrateKbps);
    }

    [Fact]
    public async Task Changing_the_port_while_live_is_allowed_but_undoing_it_waits_until_the_stream_ends()
    {
        var original = _settings.Current.Relay.IngestPort;
        _settings.Update(s => s.Relay.IngestPort = original + 1, HistoryWords.ChangedPort);
        _live = true;

        var refused = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.False(refused.Done);
        Assert.Equal(HistoryWords.StopTheStreamFirst, refused.Blocked);
        Assert.Equal(original + 1, _settings.Current.Relay.IngestPort);
        Assert.NotNull(_history.NextUndo);

        _live = false;
        var done = await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.True(done.Done);
        Assert.Equal(original, _settings.Current.Relay.IngestPort);
    }

    [Fact]
    public async Task Switching_the_engine_or_the_other_pc_choice_is_also_refused_while_live_but_a_bitrate_undo_is_not()
    {
        _settings.Update(s => s.Relay.AllowLanIngest = true, HistoryWords.ChangedOtherPc);
        _settings.Update(s => s.Relay.ObsVideoBitrateKbps = 3000, HistoryWords.ChangedVideoQuality);
        _live = true;

        Assert.True((await _history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        var refused = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HistoryWords.StopTheStreamFirst, refused.Blocked);
        Assert.True(_settings.Current.Relay.AllowLanIngest);
    }

    [Fact]
    public async Task Undoing_an_engine_switch_while_a_recording_runs_on_the_record_page_is_refused_and_the_recording_keeps_going()
    {
        _settings.Update(s => s.VideoEngine = VideoEngineKind.OwnObs, HistoryWords.SwitchedVideoEngine);
        var chosen = _settings.Current.VideoEngine;
        _recording.Status = new OfflineRecordingStatus(StreamRecordingPhase.Recording);

        var refused = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HistoryWords.StopTheRecordingFirst, refused.Blocked);
        Assert.Equal(chosen, _settings.Current.VideoEngine);
        Assert.Equal(StreamRecordingPhase.Recording, _recording.Status.Phase);
        Assert.NotNull(_history.NextUndo);

        _recording.Status = new OfflineRecordingStatus();
        Assert.True((await _history.UndoAsync(TestContext.Current.CancellationToken)).Done);
    }

    private sealed class FakeOfflineRecording : IOfflineRecording
    {
        public OfflineRecordingStatus Status { get; set; } = new();
        public event EventHandler? Changed { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ToggleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TimeSpan?> MarkAsync(CancellationToken cancellationToken = default) => Task.FromResult<TimeSpan?>(null);
    }

    [Fact]
    public async Task A_shortcut_set_and_cleared_makes_one_entry_each_and_undo_puts_the_old_binding_back()
    {
        _settings.Update(s => s.Hotkeys.GoLive = "Ctrl+Alt+1", HistoryWords.ChangedShortcut);
        _settings.Update(s => s.Hotkeys.GoLive = null, HistoryWords.ChangedShortcut);

        await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Ctrl+Alt+1", _settings.Current.Hotkeys.GoLive);
        await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual("Ctrl+Alt+1", _settings.Current.Hotkeys.GoLive);
    }

    [Fact]
    public async Task A_destination_server_change_undoes_and_the_entry_names_no_server()
    {
        const string server = "rtmp://made-up.example/live";
        var original = _settings.Current.Destinations.First(d => d.Id == DestinationSettings.TwitchId).ServerUrl;
        _settings.Update(s => s.Destinations.First(d => d.Id == DestinationSettings.TwitchId).ServerUrl = server, HistoryWords.ChangedServer, "dest.server.twitch");

        Assert.DoesNotContain("made-up", _history.NextUndo!.Description);
        await _history.UndoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(original, _settings.Current.Destinations.First(d => d.Id == DestinationSettings.TwitchId).ServerUrl);
        await _history.RedoAsync(TestContext.Current.CancellationToken);
        Assert.Equal(server, _settings.Current.Destinations.First(d => d.Id == DestinationSettings.TwitchId).ServerUrl);
    }

    [Fact]
    public async Task Window_spots_and_dismissed_notes_are_still_never_recorded()
    {
        _settings.Update(s => s.ChatWindow.Placement = new WindowPlacement { Left = 5 }, "x");
        _settings.Update(s => s.ChatPanel.DismissedNotes.Add("n"), "y");

        Assert.Null(_history.NextUndo);
        await Task.CompletedTask;
    }
}
