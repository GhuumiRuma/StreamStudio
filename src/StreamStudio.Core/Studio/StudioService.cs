using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.History;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Studio;

internal sealed class StudioService : IStudioService, IPropertyStore, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly AppPaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StudioService> _logger;
    private ITimer? _timer;
    private StudioState _current;
    private bool _dirty;
    // Saves that took the change (so it is no longer dirty) but haven't finished writing it.
    private int _savesInFlight;
    private bool _disposed;

    private readonly IUndoHistory? _history;

    public StudioService(AppPaths paths, TimeProvider timeProvider, ILogger<StudioService> logger, IUndoHistory? history = null)
    {
        _history = history;
        _paths = paths;
        _timeProvider = timeProvider;
        _logger = logger;
        var result = JsonFile.Load(paths.StudioFile, StudioState.CreateDefault, StudioState.CurrentSchemaVersion, "studio", logger);
        _current = Normalize(result.Value);
        LoadWarning = result.Warning;
    }

    public StudioState Current => _current;

    public string? LoadWarning { get; }

    public event EventHandler<StudioChangedEventArgs>? Changed;

    public StudioState Update(string area, Action<StudioState> mutate) => Update(area, mutate, null);

    public StudioState Update(string area, Action<StudioState> mutate, string? description, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        return Commit(area, state =>
        {
            mutate(state);
            return state;
        }, description, mergeKey, out _);
    }

    void IPropertyStore.ReplayChanges(string area, IReadOnlyList<PropertyChange> changes,     bool undo, out int leftAlone, out IReadOnlyList<PropertyChange> refreshed)
    {
        var skipped = 0;
            IReadOnlyList<PropertyChange> swapped = changes;
            Commit(area, state => PropertyChanges.Apply(state, changes, undo, out skipped, out swapped), null, null, out _);
        leftAlone = skipped;
            refreshed = swapped;
    }

    private StudioState Commit(string area, Func<StudioState, StudioState> transform, string? description, string? mergeKey, out StudioState previous)
    {
        StudioState next;
        // Between publishing the new state and recording it, a file the change dropped belongs to neither: keep the clean-up away.
        var hold = _history?.HoldFiles();
        try
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                previous = _current;
                next = Normalize(transform(StudioJson.DeepClone(_current)));
                _current = next;
                _dirty = true;
                ScheduleSaveLocked();
            }

            if (_history is { } history && history.WouldRecord(description is not null))
            {
                var changes = PropertyChanges.Diff(previous, next);
                if (changes.Count > 0) history.Record(new PropertyEntry(this, area, description ?? "", changes) { MergeKey = mergeKey });
            }
        }
        finally
        {
            hold?.Dispose();
        }

        // Listeners run outside the action group: what they start, and the changes they make, are not part of it.
        using (_history?.SuppressGroup())
        {
            Changed?.Invoke(this, new StudioChangedEventArgs(area));
        }

        return next;
    }

    public async Task FlushAsync()
    {
        StudioState? snapshot = null;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (_dirty)
            {
                snapshot = _current;
                _dirty = false;
                _savesInFlight++;
            }
        }

        if (snapshot is null)
        {
            // A save may have taken the change and still be writing (or about to); wait for every one so quitting cannot finish first.
            do
            {
                await _saveGate.WaitAsync().ConfigureAwait(false);
                _saveGate.Release();
                lock (_gate) if (_savesInFlight == 0) return;
                await Task.Delay(1).ConfigureAwait(false);
            }
            while (true);
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    public async Task<bool> FlushAndConfirmAsync()
    {
        StudioState snapshot;
        lock (_gate)
        {
            // After dispose nothing may be written: the answer is "not saved", so callers keep what they would have removed.
            if (_disposed) return false;
            _timer?.Dispose();
            _timer = null;
            snapshot = _current;
            _dirty = false;
            _savesInFlight++;
        }

        return await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        try
        {
            FlushAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save studio.json while closing Stream Studio.");
        }
    }

    internal static StudioState Normalize(StudioState state)
    {
        state.SchemaVersion = Math.Max(1, state.SchemaVersion);
        state.Soundboards ??= [];
        state.Stickers ??= [];
        state.StickerGroups ??= [];
        state.Goals ??= [];
        state.Timers ??= [];
        state.Texts ??= [];
        state.Socials ??= [];
        state.Screens ??= [];
        state.Chat ??= new ChatOverlaySettings();
        state.MasterVolume = Clamp01(state.MasterVolume);
        if (state.Soundboards.Count == 0)
        {
            state.Soundboards.Add(new Soundboard { Id = StudioIds.New(), Name = "My sounds" });
        }

        foreach (var board in state.Soundboards)
        {
            board.Sounds ??= [];
            board.Groups ??= [];
        }

        EnsureIds(state.Soundboards.Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));
        EnsureIds(state.Soundboards.SelectMany(b => b.Groups).Select(g => ((Func<string>)(() => g.Id), (Action<string>)(v => g.Id = v))));
        EnsureIds(state.Soundboards.SelectMany(b => b.Sounds).Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));
        EnsureIds(state.Stickers.Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));
        EnsureIds(state.StickerGroups.Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));
        EnsureIds(state.Goals.Select(g => ((Func<string>)(() => g.Id), (Action<string>)(v => g.Id = v))));
        EnsureIds(state.Timers.Select(t => ((Func<string>)(() => t.Id), (Action<string>)(v => t.Id = v))));
        EnsureIds(state.Texts.Select(t => ((Func<string>)(() => t.Id), (Action<string>)(v => t.Id = v))));
        EnsureIds(state.Socials.Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));
        EnsureIds(state.Screens.Select(s => ((Func<string>)(() => s.Id), (Action<string>)(v => s.Id = v))));

        foreach (var board in state.Soundboards)
        {
            if (string.IsNullOrWhiteSpace(board.Name)) board.Name = "Soundboard";
            foreach (var group in board.Groups)
            {
                if (string.IsNullOrWhiteSpace(group.Name)) group.Name = "Group";
            }
            foreach (var sound in board.Sounds)
            {
                sound.Volume = Clamp01(sound.Volume);
                if (!board.Groups.Any(g => g.Id == sound.GroupId)) sound.GroupId = null;
            }
        }

        foreach (var sticker in state.Stickers)
        {
            sticker.Box ??= LayoutBox.CenteredInSafeZone(300, 300);
            NormalizeBox(sticker.Box);
            sticker.Opacity = Clamp01(sticker.Opacity);
            if (sticker.AutoHideSeconds is < 1) sticker.AutoHideSeconds = 1;
        }

        var stickerIds = state.Stickers.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var group in state.StickerGroups)
        {
            group.StickerIds = (group.StickerIds ?? [])
                .Where(stickerIds.Contains)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        foreach (var goal in state.Goals)
        {
            goal.Box ??= LayoutBox.CenteredInSafeZone(560, 110, 40);
            NormalizeBox(goal.Box);
            if (goal.Target <= 0) goal.Target = 100;
            goal.Current = Math.Max(0, goal.Current);
        }

        foreach (var timer in state.Timers)
        {
            timer.Box ??= LayoutBox.CenteredInSafeZone(420, 140, 60);
            timer.Style ??= new TextStyle { FontSize = 72 };
            NormalizeBox(timer.Box);
            timer.ElapsedMsBeforeRun = Math.Max(0, timer.ElapsedMsBeforeRun);
            timer.DurationMs = Math.Max(0, timer.DurationMs);
        }

        foreach (var social in state.Socials)
        {
            social.Network ??= "";
            social.Handle ??= "";
        }

        var socialIds = state.Socials.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var text in state.Texts)
        {
            text.Box ??= LayoutBox.CenteredInSafeZone(560, 90, 900);
            text.Style ??= new TextStyle();
            NormalizeBox(text.Box);
            if (text.AutoHideSeconds is < 1) text.AutoHideSeconds = 1;
            if (text.SceneIntroSeconds is < 1) text.SceneIntroSeconds = 1;

            // An empty list is meaningful ("no scene"), so only null stays null.
            text.Scenes = text.Scenes?.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();
            text.SocialIds = text.SocialIds?.Where(socialIds.Contains).Distinct(StringComparer.Ordinal).ToList();
        }

        var timerIds = state.Timers.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var screen in state.Screens)
        {
            screen.Background ??= new ScreenBackground();
            screen.TitleStyle ??= new TextStyle { FontSize = 110, Background = "transparent" };
            if (screen.TimerId is not null && !timerIds.Contains(screen.TimerId)) screen.TimerId = null;
            screen.MusicVolume = Clamp01(screen.MusicVolume);
        }

        var screenIds = state.Screens.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        if (state.ActiveScreenId is not null && !screenIds.Contains(state.ActiveScreenId)) state.ActiveScreenId = null;

        state.Chat.Box ??= new LayoutBox { X = 1440, Y = 120, Width = 440, Height = 640 };
        NormalizeBox(state.Chat.Box);
        state.Chat.MaxMessages = Math.Clamp(state.Chat.MaxMessages, 1, 50);
        state.Chat.FadeAfterSeconds = Math.Max(0, state.Chat.FadeAfterSeconds);
        state.Chat.BotNames ??= [];
        state.Chat.BlockedUsers ??= [];
        NormalizeAlerts(state);
        NormalizeStickerTriggers(state);
        return state;
    }

    private static void NormalizeStickerTriggers(StudioState state)
    {
        var stickers = state.Stickers.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var groups = state.StickerGroups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var board in state.Soundboards)
            foreach (var sound in board.Sounds) sound.Stickers = StickerTrigger.Clean(sound.Stickers, stickers, groups);
        foreach (var goal in state.Goals) goal.CelebrationStickers = StickerTrigger.Clean(goal.CelebrationStickers, stickers, groups);
        foreach (var timer in state.Timers) timer.EndStickers = StickerTrigger.Clean(timer.EndStickers, stickers, groups);
        foreach (var rule in state.Alerts.Rules) rule.Stickers = StickerTrigger.Clean(rule.Stickers, stickers, groups);
        foreach (var reward in state.Alerts.SoundRewards.Where(static reward => reward is not null))
            reward.Stickers = StickerTrigger.Clean(reward.Stickers, stickers, groups);
    }

    internal const int MinAlertSeconds = 2;
    internal const int MaxAlertSeconds = 30;
    internal const int MaxAlertGapSeconds = 10;
    internal const int MaxAlertMinimum = 1_000_000;
    private const int MaxSoundNameLength = 100;

    /// <summary>
    /// Exactly one rule per kind, in the Alerts page's order (missing ones are added with their defaults, extra or unknown
    /// ones dropped), with every number in range, her words short and on one line, and only valid media ids. A studio.json
    /// from before alerts existed gets the defaults, with alerts off.
    /// </summary>
    private static void NormalizeAlerts(StudioState state)
    {
        var alerts = state.Alerts ??= new AlertSettings();
        alerts.Box ??= new AlertSettings().Box;
        NormalizeBox(alerts.Box);
        alerts.GapSeconds = Math.Clamp(alerts.GapSeconds, 0, MaxAlertGapSeconds);
        alerts.SoundRewards ??= [];
        foreach (var reward in alerts.SoundRewards.Where(static reward => reward is not null))
        {
            reward.SoundMediaId = reward.SoundMediaId is not null && MediaIds.KindOf(reward.SoundMediaId) == MediaKind.Audio ? reward.SoundMediaId : null;
            reward.SoundName = reward.SoundMediaId is not null && AlertText.Clean(reward.SoundName, MaxSoundNameLength) is { Length: > 0 } soundName ? soundName : null;
            reward.Volume = Clamp01(reward.Volume);
        }
        var saved = (alerts.Rules ?? []).Where(static rule => rule is not null).ToList();
        var rules = new List<AlertRule>(AlertCatalog.All.Count);
        foreach (var info in AlertCatalog.All)
        {
            var rule = saved.FirstOrDefault(r => r.Kind == info.Kind) ?? AlertCatalog.NewRule(info.Kind);
            if (string.IsNullOrEmpty(rule.Id)) rule.Id = info.Kind.ToString();
            rule.Volume = Clamp01(rule.Volume);
            rule.Seconds = Math.Clamp(rule.Seconds, MinAlertSeconds, MaxAlertSeconds);
            rule.Minimum = Math.Clamp(rule.Minimum, 0, MaxAlertMinimum);
            rule.Text = AlertText.Clean(rule.Text, AlertText.MaxTemplateLength) is { Length: > 0 } text ? text : info.DefaultText;
            rule.SoundMediaId = MediaIds.IsValid(rule.SoundMediaId) ? rule.SoundMediaId : null;
            rule.SoundName = rule.SoundMediaId is not null && AlertText.Clean(rule.SoundName, MaxSoundNameLength) is { Length: > 0 } name ? name : null;
            rule.ImageMediaId = MediaIds.IsValid(rule.ImageMediaId) ? rule.ImageMediaId : null;
            if (rule.ImageKind == MediaKind.Audio || !Enum.IsDefined(rule.ImageKind)) rule.ImageKind = MediaKind.Image;
            rules.Add(rule);
        }

        alerts.Rules = rules;
    }

    private void ScheduleSaveLocked()
    {
        _timer?.Dispose();
        _timer = _timeProvider.CreateTimer(static state => _ = ((StudioService)state!).SaveDirtyAsync(), this, SaveDelay, Timeout.InfiniteTimeSpan);
    }

    private async Task SaveDirtyAsync()
    {
        StudioState snapshot;
        lock (_gate)
        {
            if (!_dirty) return;
            snapshot = _current;
            _dirty = false;
            _savesInFlight++;
            _timer?.Dispose();
            _timer = null;
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    private async Task<bool> SaveSnapshotAsync(StudioState snapshot)
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!ReferenceEquals(snapshot, _current)) return false;
            }
            JsonFile.Save(_paths.StudioFile, snapshot);
            lock (_gate) return ReferenceEquals(snapshot, _current) && !_dirty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save studio.json. Stream Studio will try again after the next studio change.");
            lock (_gate)
            {
                _dirty = true;
            }
            return false;
        }
        finally
        {
            lock (_gate) _savesInFlight--;
            _saveGate.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static void EnsureIds(IEnumerable<(Func<string> Get, Action<string> Set)> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (get, set) in items)
        {
            var id = get();
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                do
                {
                    id = StudioIds.New();
                }
                while (!seen.Add(id));
                set(id);
            }
        }
    }

    private static void NormalizeBox(LayoutBox box)
    {
        box.Width = Math.Max(1, box.Width);
        box.Height = Math.Max(1, box.Height);
    }

    private static double Clamp01(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
}

internal sealed class StudioFlushHostedService(StudioService studio) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => studio.FlushAsync();
}
