using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.Shortcuts;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.App.Shell;

/// <summary>
/// Registers the global shortcuts (Stream Deck "Hotkey" buttons press them too) and does what they say. Scene and
/// source shortcuts only exist while the video engine or OBS is connected, and follow renames. The chat window's
/// shortcut only exists while the window is open. Her sounds' keys only exist while she's live, or while she's testing
/// them (<see cref="ISoundKeys"/>), so the rest of the time her game gets those keys. A shortcut that can't do its job
/// says why in a tray balloon, because she may be in a game with Stream Studio hidden.
/// </summary>
internal sealed class HotkeyCoordinator(
    ISettingsService settings,
    IStudioService studio,
    IStudioEvents events,
    IHotkeyService hotkeys,
    IObsAudio audio,
    IObsController obs,
    IObsConnection connection,
    IObsStudio scenes,
    IRelayEngine relay,
    IToolsManager tools,
    ISecretStore secrets,
    ISecretMasker masker,
    TrayIconService tray,
    IChatWindow chatWindow,
    ISoundKeys soundKeys,
    Core.Recording.IOfflineRecording recording,
    TimeProvider timeProvider,
    ILogger<HotkeyCoordinator> logger) : IHostedService
{
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly object _renameGate = new();
    private readonly ChatShortcutWatch _chatShortcut = new();
    private readonly SoundKeysWatch _soundKeysWatch = new();
    private IReadOnlyList<HotkeyBinding>? _applied;
    private Task _renames = Task.CompletedTask;
    private int _streamingBusy;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (hotkeys is WpfHotkeyService wpf)
        {
            await wpf.InitializeAsync(cancellationToken);
            wpf.Pressed += OnPressed;
        }

        settings.Changed += OnChanged;
        studio.Changed += OnStudioChanged;
        scenes.StateChanged += OnChanged;
        chatWindow.Changed += OnChanged;
        soundKeys.Changed += OnChanged;
        hotkeys.Changed += OnHotkeysChanged;
        connection.EventReceived += OnObsEvent;
        await ApplyAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnChanged;
        studio.Changed -= OnStudioChanged;
        scenes.StateChanged -= OnChanged;
        chatWindow.Changed -= OnChanged;
        soundKeys.Changed -= OnChanged;
        hotkeys.Changed -= OnHotkeysChanged;
        connection.EventReceived -= OnObsEvent;
        if (hotkeys is WpfHotkeyService wpf) wpf.Pressed -= OnPressed;

        // A rename that just happened is saved before the app closes.
        Task pending;
        lock (_renameGate) pending = _renames;
        try { await pending.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
    }

    private void OnChanged(object? sender, EventArgs e) => _ = ApplyLoggedAsync();
    private void OnStudioChanged(object? sender, StudioChangedEventArgs e) => _ = ApplyLoggedAsync();

    private async Task ApplyLoggedAsync()
    {
        try { await ApplyAsync(CancellationToken.None); }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException) { }
        catch (Exception ex) { logger.LogWarning(ex, "Could not refresh global shortcuts"); }
    }

    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        if (hotkeys is not WpfHotkeyService wpf) return;
        await _applyGate.WaitAsync(cancellationToken);
        try
        {
            // Scenes change often (every drag in Studio), so the shortcuts are only registered again when they differ. The
            // chat window's shortcut comes and goes with the window; locking, unlocking or moving it changes nothing here.
            // Her sounds' keys come and go with her stream and her key test; her other shortcuts stay all the time.
            var bindings = HotkeyBindingMapper.CreateBindings(studio.Current, settings.Current.Hotkeys, scenes.State, chatWindow.IsOpen, soundKeys.State.On);
            if (_applied is not null && _applied.SequenceEqual(bindings)) return;
            await wpf.SetBindingsAsync(bindings, cancellationToken);
            _applied = bindings;
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>
    /// When the open chat window's shortcut can't be registered (another app has its keys, say), a balloon says how else
    /// to unlock it, once each time it opens: she may be in her game, where nothing else would tell her. The same for her
    /// sounds' keys, once each time they switch on (she went live, or started a test).
    /// </summary>
    private void OnHotkeysChanged(object? sender, EventArgs e)
    {
        IReadOnlyList<HotkeyBindingStatus> current;
        try
        {
            current = hotkeys.Current;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Couldn't read the shortcuts");
            return;
        }

        try
        {
            if (_chatShortcut.Check(current) is { } problem)
            {
                logger.LogInformation("The chat window's shortcut couldn't be registered ({Status}).", problem.Status.Status);
                Problem(ChatWindowPresenter.ShortcutProblemTitle, ChatWindowPresenter.ShortcutProblem(problem));
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Couldn't check the chat window's shortcut");
        }

        try
        {
            var failed = _soundKeysWatch.Check(current, soundKeys.State.On);
            if (failed.Count > 0)
            {
                // Only how many: sound names stay out of the log.
                logger.LogInformation("{Count} sound keys couldn't be registered.", failed.Count);
                var (title, text) = SoundKeysPresenter.KeysProblem(failed);
                Problem(title, text);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Couldn't check the sound keys");
        }
    }

    // On a background thread, and the event's data isn't kept after it returns: read the names now, save them in order later.
    private void OnObsEvent(object? sender, ObsEvent e)
    {
        HotkeyRename? rename;
        try { rename = HotkeyRenames.FromEvent(e); }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Couldn't read a rename event");
            return;
        }

        if (rename is null) return;
        lock (_renameGate)
        {
            _renames = _renames.ContinueWith(_ => FollowRename(rename), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void FollowRename(HotkeyRename rename)
    {
        try
        {
            if (!HotkeyRenames.Affects(settings.Current.Hotkeys, rename)) return;
            settings.Update(s => HotkeyRenames.Apply(s.Hotkeys, rename));
            logger.LogInformation(rename.Kind == HotkeyRenameKind.Scene ? "A renamed scene kept its shortcuts." : "A renamed source kept its shortcuts.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't move shortcuts to a renamed scene or source");
        }
    }

    private void OnPressed(object? sender, HotkeyBinding binding)
    {
        try
        {
            var now = timeProvider.GetUtcNow();
            var intent = binding.Intent;
            switch (intent.Kind)
            {
                // A sound's key is let go of when her keys switch off; one pressed just before that doesn't play.
                case HotkeyIntentKind.PlaySound when intent.TargetId is not null:
                    if (!soundKeys.State.On) break;
                    events.PlaySound(intent.TargetId);
                    // Not which one: sound names stay out of the log.
                    logger.LogInformation("Sound key: played a sound.");
                    break;
                case HotkeyIntentKind.StopAllSounds: events.StopAllSounds(); break;
                case HotkeyIntentKind.ToggleSticker when intent.TargetId is not null: studio.Update(StudioAreas.Stickers, s => StudioActions.ToggleSticker(s, intent.TargetId, now)); break;
                case HotkeyIntentKind.ToggleStickerGroup when intent.TargetId is not null: studio.Update(StudioAreas.Stickers, s => StudioActions.ToggleStickerGroup(s, intent.TargetId, now)); break;
                case HotkeyIntentKind.ToggleText when intent.TargetId is not null: studio.Update(StudioAreas.Texts, s => StudioActions.ToggleText(s, intent.TargetId, now)); break;
                case HotkeyIntentKind.ToggleScreen when intent.TargetId is not null: studio.Update(StudioAreas.Screens, s => StudioActions.ToggleScreen(s, intent.TargetId)); break;
                case HotkeyIntentKind.ClearScreen: studio.Update(StudioAreas.Screens, StudioActions.ClearScreen); break;
                case HotkeyIntentKind.ToggleMicMute: _ = ToggleMicMuteAsync(); break;
                case HotkeyIntentKind.GoLive: _ = ChangeStreamingAsync(start: true); break;
                case HotkeyIntentKind.StopStreaming: _ = ChangeStreamingAsync(start: false); break;
                case HotkeyIntentKind.ToggleRecording: _ = RecordingShortcutAsync(intent.Kind); break;
                case HotkeyIntentKind.PauseRecording: _ = RecordingShortcutAsync(intent.Kind); break;
                case HotkeyIntentKind.MarkMoment: _ = RecordingShortcutAsync(intent.Kind); break;
                case HotkeyIntentKind.SwitchScene when intent.TargetId is not null: _ = SwitchSceneAsync(intent.TargetId); break;
                case HotkeyIntentKind.ToggleSource when intent.TargetId is not null && intent.SourceName is not null: _ = ToggleSourceAsync(intent.TargetId, intent.SourceName); break;
                case HotkeyIntentKind.ToggleChatWindow: chatWindow.ToggleLock(); break;
            }
        }
        catch (NotImplementedException) { logger.LogDebug("Studio action is not implemented yet in this worktree."); }
        catch (Exception ex) { logger.LogWarning(ex, "Global shortcut failed"); }
    }

    private async Task ToggleMicMuteAsync()
    {
        try
        {
            var muted = await audio.ToggleMicMuteAsync();
            if (muted is null)
            {
                logger.LogInformation("Mute shortcut: there's no microphone to mute.");
                Problem("Mic shortcut didn't work", ShortcutsPresenter.MicProblem(settings.Current, connection.IsConnected));
                return;
            }

            logger.LogInformation(muted.Value ? "Mute shortcut: mic muted." : "Mute shortcut: mic unmuted.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The mute shortcut couldn't reach the mic");
            Problem("Mic shortcut didn't work", Describe(ex));
        }
    }

    /// <summary>
    /// Recording keys: start/stop, pause/resume and mark. A key pressed when it can't do anything says why in a balloon,
    /// because she's probably in a game.
    /// </summary>
    private async Task RecordingShortcutAsync(HotkeyIntentKind kind)
    {
        const string title = "Recording shortcut didn't work";
        try
        {
            var status = recording.Status;
            switch (kind)
            {
                case HotkeyIntentKind.ToggleRecording:
                    await recording.ToggleAsync();
                    if (recording.Status.Phase == Core.Recording.StreamRecordingPhase.Failed && recording.Status.Problem is { } problem) Problem(title, problem);
                    break;
                case HotkeyIntentKind.PauseRecording when status.Phase == Core.Recording.StreamRecordingPhase.Recording:
                    await recording.SetPausedAsync(!status.Paused);
                    break;
                case HotkeyIntentKind.MarkMoment:
                    if (await recording.MarkAsync() is null)
                    {
                        Problem(title, "Start recording a video first, then mark moments while you record.");
                        return;
                    }

                    logger.LogInformation("Mark shortcut: marked a moment.");
                    break;
                default:
                    Problem(title, "Start recording a video first.");
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A recording shortcut failed");
            Problem(title, Describe(ex));
        }
    }

    /// <summary>
    /// Go live and stop do what the Go live button does, without asking first. A press while it's already in that state
    /// does nothing, so a Stream Deck key pressed twice is harmless.
    /// </summary>
    private async Task ChangeStreamingAsync(bool start)
    {
        if (Interlocked.Exchange(ref _streamingBusy, 1) == 1) return;
        var title = start ? "Couldn't go live" : "Couldn't stop streaming";
        try
        {
            var current = settings.Current;
            var status = obs.Status;
            var live = status.Streaming || relay.Status.Phase == RelayPhase.Live;
            if (start == live) return;

            var blocked = start
                ? ShortcutsPresenter.GoLiveBlocked(current, tools.Status, status, id => secrets.Get(SecretNames.DestinationKey(id)))
                : ShortcutsPresenter.StopBlocked(current, status);
            if (blocked is not null)
            {
                logger.LogInformation(start ? "Go live shortcut: not ready. {Reason}" : "Stop streaming shortcut: not ready. {Reason}", masker.Mask(blocked));
                Problem(title, blocked);
                return;
            }

            logger.LogInformation(start ? "Go live shortcut: starting the stream." : "Stop streaming shortcut: stopping the stream.");
            if (start) await obs.StartStreamingAsync();
            else await obs.StopStreamingAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, start ? "The go live shortcut couldn't start streaming" : "The stop streaming shortcut couldn't stop streaming");
            Problem(title, Describe(ex));
        }
        finally
        {
            Volatile.Write(ref _streamingBusy, 0);
        }
    }

    /// <summary>Switches what viewers see, even when "Preview before viewers see it" is on.</summary>
    private async Task SwitchSceneAsync(string sceneName)
    {
        try
        {
            if (scenes.State.FindScene(sceneName) is null) return;
            await scenes.SwitchToSceneAsync(sceneName);
            logger.LogInformation("Scene shortcut: switched scenes.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The scene shortcut couldn't switch scenes");
            Problem("Couldn't switch scenes", Describe(ex));
        }
    }

    /// <summary>Shows or hides every copy of the source in the scene, following the one nearest the front.</summary>
    private async Task ToggleSourceAsync(string sceneName, string sourceName)
    {
        try
        {
            var state = scenes.State;
            if (state.FindScene(sceneName) is not { } scene) return;
            var items = state.ItemsShown(scene).Where(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal)).ToList();
            if (items.Count == 0) return;
            var show = !items[0].Enabled;
            foreach (var item in items) await scenes.SetItemEnabledAsync(sceneName, item.Id, show);
            logger.LogInformation(show ? "Show/hide shortcut: shown." : "Show/hide shortcut: hidden.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The show/hide shortcut couldn't change a source");
            Problem("Couldn't show or hide " + Shorten(sourceName), Describe(ex));
        }
    }

    private string Describe(Exception ex) => masker.Mask(ObsErrors.Describe(ex, settings.Current.UsesBuiltInEngine()));

    private void Problem(string title, string text) => tray.ShowBalloon(title, text, problem: true);

    // Balloon titles are short (63 characters at most).
    private static string Shorten(string name) => name.Length <= 32 ? name : name[..31] + "…";
}
