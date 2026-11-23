using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

// Edits to a source: its settings, its effects, and the mixer (volume and "hear it in my headphones").
// Muting and unmuting is a live control and never comes through here.
public sealed partial class EngineChanges
{
    internal static string GoneReason => Gone;

    /// <summary>What an effect looked like when it left, so it can come back at the same place, in the same state.</summary>
    private sealed class FilterHold
    {
        public string Kind { get; set; } = "";

        public JsonObject Settings { get; set; } = new();

        public int Index { get; set; }

        public bool Enabled { get; set; } = true;
    }

    /// <summary>Changes some of a source's settings. <paramref name="undo"/> holds the same fields as they were. Edits with the same <paramref name="mergeKey"/> in a row become one entry.</summary>
    public Task ChangeInputSettingsAsync(string source, JsonObject changes, JsonObject undo, string? mergeKey = null, Func<CancellationToken, Task<JsonObject?>>? followUp = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(undo);
        var description = HistoryWords.ChangedSource(source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await _studio.SetInputSettingsAsync(source, changes, ct).ConfigureAwait(false);
            var redo = (JsonObject)changes.DeepClone();
            if (followUp is not null && await followUp(ct).ConfigureAwait(false) is { } extra)
            {
                foreach (var (key, value) in extra) redo[key] = value?.DeepClone();
            }

            var back = (JsonObject)undo.DeepClone();
            // A private link is never kept in history: undo would otherwise blank the page, and redo would hold the link itself.
            var hadPrivateLink = WithoutPrivateLink(back) | WithoutPrivateLink(redo);
            _history.Record(Edit(description, SourcesArea,
                c => back.Count == 0 && hadPrivateLink ? throw new HistoryCannotApplyException(HistoryWords.PrivateLinkNotKept) : SetInputSettingsAsync(src, back, c),
                c => redo.Count == 0 && hadPrivateLink ? throw new HistoryCannotApplyException(HistoryWords.PrivateLinkNotKept) : SetInputSettingsAsync(src, redo, c),
                MergeKeyFor("settings", src, mergeKey)));
            return true;
        }, cancellationToken);
    }

    private static bool WithoutPrivateLink(JsonObject settings)
    {
        if (settings["url"] is not JsonValue value || !value.TryGetValue<string>(out var url)) return false;
        if (url.Length > 0 && !global::StreamStudio.Engine.Contracts.Secrets.WebAddressSecrets.IsPrivateUrl(url)) return false;
        settings.Remove("url");
        settings.Remove("is_local_file");
        return true;
    }

    /// <summary>Saves a settings form for a source or one of its effects, taking its own snapshot first. Edits to the same field in a row become one entry.</summary>
    public async Task ChangeFormSettingsAsync(string source, string? effect, JsonObject changes, string? field, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        System.Text.Json.JsonElement current;
        if (effect is { Length: > 0 })
        {
            var found = await _studio.GetSourceFiltersAsync(source, cancellationToken).ConfigureAwait(false);
            current = found.FirstOrDefault(f => string.Equals(f.Name, effect, StringComparison.Ordinal))?.Settings ?? default;
        }
        else
        {
            current = await _studio.GetInputSettingsAsync(source, cancellationToken).ConfigureAwait(false);
        }

        var undo = current.ValueKind == System.Text.Json.JsonValueKind.Object ? ObsSources.UndoSettings(current, changes) : new JsonObject();
        var key = field ?? string.Join(",", changes.Select(c => c.Key).Order(StringComparer.Ordinal));
        if (effect is { Length: > 0 }) await ChangeEffectSettingsAsync(source, effect, changes, undo, key, cancellationToken).ConfigureAwait(false);
        else await ChangeInputSettingsAsync(source, changes, undo, key, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes some of an effect's settings (the green screen, or any other effect form).</summary>
    public Task ChangeEffectSettingsAsync(string source, string effect, JsonObject changes, JsonObject undo, string? mergeKey = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(undo);
        var description = HistoryWords.ChangedEffect(effect, source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            var back = (JsonObject)undo.DeepClone();
            // An effect lists only the settings that differ from its defaults, so a field never changed has no old value to
            // come back to; its default is that value.
            if (changes.Any(c => !back.ContainsKey(c.Key)) && await FindEffectAsync(src, effect, ct).ConfigureAwait(false) is { } existing)
            {
                var defaults = await _studio.GetSourceFilterDefaultSettingsAsync(existing.Kind, ct).ConfigureAwait(false);
                if (defaults.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (var field in defaults.EnumerateObject().Where(f => changes.ContainsKey(f.Name) && !back.ContainsKey(f.Name)))
                    {
                        back[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                    }
                }
            }

            await _studio.SetSourceFilterSettingsAsync(source, effect, changes, ct).ConfigureAwait(false);
            var redo = (JsonObject)changes.DeepClone();
            _history.Record(Edit(description, SourcesArea,
                c => back.Count == 0 ? throw new HistoryCannotApplyException(HistoryWords.NothingToPutBack) : SetEffectSettingsAsync(src, effect, back, c),
                c => SetEffectSettingsAsync(src, effect, redo, c),
                MergeKeyFor("effect:" + effect, src, mergeKey)));
            return true;
        }, cancellationToken);
    }

    /// <summary>Raised after Undo or Redo set a look back, so an open editor shows it. The settings are the whole look.</summary>
    public event EventHandler<LookReplayedEventArgs>? LookReplayed;

    /// <summary>
    /// Records a change to a makeup look that was just made (the editor sends them as she drags). <paramref name="before"/> and
    /// <paramref name="after"/> are the whole look. Changes with the same <paramref name="field"/> in a row become one entry.
    /// </summary>
    public void RecordLookEdit(string source, string effect, JsonObject before, JsonObject after, string description, string? field)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var src = _map.Source(source);
        var back = (JsonObject)before.DeepClone();
        var again = (JsonObject)after.DeepClone();
        _history.Record(Edit(description, SourcesArea,
            async c =>
            {
                await SetEffectSettingsAsync(src, effect, back, c).ConfigureAwait(false);
                LookReplayed?.Invoke(this, new LookReplayedEventArgs(src.Name, effect, back));
            },
            async c =>
            {
                await SetEffectSettingsAsync(src, effect, again, c).ConfigureAwait(false);
                LookReplayed?.Invoke(this, new LookReplayedEventArgs(src.Name, effect, again));
            },
            MergeKeyFor("look:" + effect, src, field)));
    }

    /// <summary>Adds an effect to a source. Undo takes it off again; redo puts it back where it was, as it was.</summary>
    public Task AddEffectAsync(string source, string effect, string kind, JsonObject? settings, CancellationToken cancellationToken = default)
    {
        var description = HistoryWords.AddedEffect(effect, source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await _studio.CreateSourceFilterAsync(source, effect, kind, settings, ct).ConfigureAwait(false);
            var hold = new FilterHold { Kind = kind, Settings = (JsonObject?)settings?.DeepClone() ?? new JsonObject() };
            if (await FindEffectAsync(src, effect, ct).ConfigureAwait(false) is { } made) Capture(hold, made);
            _history.Record(Edit(description, SourcesArea,
                c => TakeOffEffectAsync(src, effect, hold, c),
                c => PutOnEffectAsync(src, effect, hold, c),
                null));
            return true;
        }, cancellationToken);
    }

    /// <summary>Takes an effect off a source. Undo puts it back at the same place with the same settings.</summary>
    public Task RemoveEffectAsync(string source, string effect, CancellationToken cancellationToken = default)
    {
        var description = HistoryWords.RemovedEffect(effect, source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            var hold = new FilterHold();
            await TakeOffEffectAsync(src, effect, hold, ct).ConfigureAwait(false);
            _history.Record(Edit(description, SourcesArea,
                c => PutOnEffectAsync(src, effect, hold, c),
                c => TakeOffEffectAsync(src, effect, hold, c),
                null));
            return true;
        }, cancellationToken);
    }

    /// <summary>Turns an effect on or off.</summary>
    public Task SetEffectEnabledAsync(string source, string effect, bool enabled, CancellationToken cancellationToken = default)
    {
        var description = enabled ? HistoryWords.EffectOn(effect, source) : HistoryWords.EffectOff(effect, source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await _studio.SetSourceFilterEnabledAsync(source, effect, enabled, ct).ConfigureAwait(false);
            _history.Record(Edit(description, SourcesArea,
                c => SetEffectEnabledCoreAsync(src, effect, !enabled, c),
                c => SetEffectEnabledCoreAsync(src, effect, enabled, c),
                null));
            return true;
        }, cancellationToken);
    }

    /// <summary>Moves an effect to a new place in the list.</summary>
    public Task MoveEffectAsync(string source, string effect, int from, int to, CancellationToken cancellationToken = default)
    {
        var description = HistoryWords.MovedEffect(effect, source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await _studio.SetSourceFilterIndexAsync(source, effect, to, ct).ConfigureAwait(false);
            _history.Record(Edit(description, SourcesArea,
                c => MoveEffectCoreAsync(src, effect, from, c),
                c => MoveEffectCoreAsync(src, effect, to, c),
                null));
            return true;
        }, cancellationToken);
    }

    /// <summary>Sets how loud a source is. A drag of the slider becomes one entry.</summary>
    public Task SetVolumeAsync(string source, double volumeDb, CancellationToken cancellationToken = default)
    {
        var audio = _audio ?? throw new InvalidOperationException("There's no mixer to change.");
        var before = audio.State.Find(source)?.VolumeDb;
        var description = HistoryWords.ChangedVolume(source);
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await audio.SetVolumeDbAsync(source, volumeDb, ct).ConfigureAwait(false);
            if (before is { } was)
            {
                _history.Record(Edit(description, SourcesArea,
                    c => SetVolumeCoreAsync(audio, src, was, c),
                    c => SetVolumeCoreAsync(audio, src, volumeDb, c),
                    MergeKeyFor("volume", src, "volume")));
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Turns "hear it in my headphones" on or off for a source.</summary>
    public Task SetMonitoringAsync(string source, bool hear, CancellationToken cancellationToken = default) =>
        SetMonitorTypeAsync(source, hear ? ObsAudioMath.MonitorAndOutput : ObsAudioMath.MonitorNone, HistoryWords.HearInHeadphones(source, hear), cancellationToken);

    /// <summary>"Let viewers hear it too": she keeps hearing it, and it goes on stream as well.</summary>
    public Task LetViewersHearAsync(string source, CancellationToken cancellationToken = default) =>
        SetMonitorTypeAsync(source, ObsAudioMath.MonitorAndOutput, HistoryWords.LetViewersHear(source), cancellationToken);

    // The exact type is kept: a sound that was headphones-only must never come back on stream.
    private Task SetMonitorTypeAsync(string source, string type, string description, CancellationToken cancellationToken)
    {
        var audio = _audio ?? throw new InvalidOperationException("There's no mixer to change.");
        var before = audio.State.Find(source)?.MonitorType;
        return _history.RunActionAsync(SourcesArea, description, async ct =>
        {
            var src = _map.Source(source);
            await audio.SetMonitorTypeAsync(source, type, ct).ConfigureAwait(false);
            if (before is { } was && !string.Equals(was, type, StringComparison.Ordinal))
            {
                _history.Record(Edit(description, SourcesArea,
                    c => SetMonitorTypeCoreAsync(audio, src, was, c),
                    c => SetMonitorTypeCoreAsync(audio, src, type, c),
                    null));
            }

            return true;
        }, cancellationToken);
    }

    internal static EngineEditEntry Edit(string description, string area, Func<CancellationToken, Task> undo, Func<CancellationToken, Task> redo, string? mergeKey) =>
        new(description, area, undo, redo, mergeKey);

    private static string? MergeKeyFor(string what, SourceRef source, string? key) =>
        key is null ? null : $"{what}:{RuntimeHelpers.GetHashCode(source)}:{key}";

    private static void Capture(FilterHold hold, ObsSourceFilterInfo filter)
    {
        hold.Kind = filter.Kind;
        hold.Index = filter.Index;
        hold.Enabled = filter.Enabled;
        hold.Settings = filter.Settings.ValueKind == System.Text.Json.JsonValueKind.Object
            ? JsonNode.Parse(filter.Settings.GetRawText()) as JsonObject ?? new JsonObject()
            : new JsonObject();
    }

    private async Task<ObsSourceFilterInfo?> FindEffectAsync(SourceRef source, string effect, CancellationToken cancellationToken) =>
        (await _studio.GetSourceFiltersAsync(source.Name, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(f => string.Equals(f.Name, effect, StringComparison.Ordinal));

    private static void RequireSource(SourceRef source)
    {
        if (source.Removed) throw new HistoryCannotApplyException(Gone);
    }

    private Task SetInputSettingsAsync(SourceRef source, JsonObject settings, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return _studio.SetInputSettingsAsync(source.Name, settings, cancellationToken);
    }

    private Task SetEffectSettingsAsync(SourceRef source, string effect, JsonObject settings, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return _studio.SetSourceFilterSettingsAsync(source.Name, effect, settings, cancellationToken);
    }

    private Task SetEffectEnabledCoreAsync(SourceRef source, string effect, bool enabled, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return _studio.SetSourceFilterEnabledAsync(source.Name, effect, enabled, cancellationToken);
    }

    private Task MoveEffectCoreAsync(SourceRef source, string effect, int index, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return _studio.SetSourceFilterIndexAsync(source.Name, effect, index, cancellationToken);
    }

    private async Task TakeOffEffectAsync(SourceRef source, string effect, FilterHold hold, CancellationToken cancellationToken)
    {
        RequireSource(source);
        var found = await FindEffectAsync(source, effect, cancellationToken).ConfigureAwait(false) ?? throw new HistoryCannotApplyException(Gone);
        Capture(hold, found);
        await _studio.RemoveSourceFilterAsync(source.Name, effect, cancellationToken).ConfigureAwait(false);
    }

    private async Task PutOnEffectAsync(SourceRef source, string effect, FilterHold hold, CancellationToken cancellationToken)
    {
        RequireSource(source);
        if (await FindEffectAsync(source, effect, cancellationToken).ConfigureAwait(false) is not null) throw new HistoryBlockedException(HistoryWords.NameTaken(effect));
        await _studio.CreateSourceFilterAsync(source.Name, effect, hold.Kind, hold.Settings, hold.Index, hold.Enabled, cancellationToken).ConfigureAwait(false);
    }

    private static Task SetVolumeCoreAsync(IObsAudio audio, SourceRef source, double volumeDb, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return audio.SetVolumeDbAsync(source.Name, volumeDb, cancellationToken);
    }

    private static Task SetMonitorTypeCoreAsync(IObsAudio audio, SourceRef source, string type, CancellationToken cancellationToken)
    {
        RequireSource(source);
        return audio.SetMonitorTypeAsync(source.Name, string.IsNullOrEmpty(type) ? ObsAudioMath.MonitorNone : type, cancellationToken);
    }
}
