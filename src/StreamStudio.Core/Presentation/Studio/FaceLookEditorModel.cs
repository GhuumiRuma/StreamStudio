using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What the editor asks the page to focus once it has drawn.</summary>
public enum FaceLookFocus { None, Name, SaveButton, Feedback, Saved }

public enum FaceLookNameMode { None, Save, Rename }

/// <summary>One of her saved looks, as the editor lists it.</summary>
public sealed record FaceLookSavedEntry(string Id, string Name, FaceLook Look);

/// <summary>Everything the makeup editor shows. The look is a copy, so a drawn page never sees it change halfway.</summary>
public sealed record FaceLookEditorState(
    FaceLook Look,
    double Steadiness,
    double Rate,
    bool HoldBack,
    bool Enabled,
    bool DisabledByCompare,
    IReadOnlyList<FaceLookSavedEntry> Saved,
    FaceLookPreset? ActivePreset,
    string? ActiveSavedId,
    string? Feedback,
    string? Problem,
    FaceLookNameMode NameMode,
    string NameText,
    string? NameProblem,
    string NameNote,
    string? LoadWarning,
    bool LibraryFull,
    int LibraryCount);

/// <summary>Makes one <see cref="FaceLookEditorModel"/> per open editor, each with its own element ids.</summary>
public sealed class FaceLookEditorModelFactory(
    IObsStudio studio,
    IFaceLookLibrary library,
    EngineChanges changes,
    FaceLookLibraryChanges libraryChanges,
    IUndoHistory history,
    ISettingsService settings,
    ILoggerFactory loggers)
{
    private int _lastId;

    public FaceLookEditorModel Create(string sourceName, string filterName, JsonElement settingsJson, bool enabled) =>
        new(studio, library, changes, libraryChanges, history, settings, loggers.CreateLogger<FaceLookEditorModel>(),
            sourceName, filterName, settingsJson, enabled, "look" + Interlocked.Increment(ref _lastId).ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>
/// The logic of the "Makeup and touch-up" editor: the look being edited, ready-made and saved looks, naming, sending every
/// change to the video engine (the newest wins) and recording it in the history. The editor draws
/// <see cref="PageModel{TState}.State"/>. Library events, undo and the engine's answers arrive on other threads, so every
/// change happens under one lock.
/// </summary>
public sealed class FaceLookEditorModel : PageModel<FaceLookEditorState>, IAsyncDisposable
{
    private readonly IObsStudio _studio;
    private readonly IFaceLookLibrary _library;
    private readonly EngineChanges _changes;
    private readonly FaceLookLibraryChanges _libraryChanges;
    private readonly SavedLibraryModel<SavedFaceLook> _names;
    private readonly IUndoHistory _history;
    private readonly ISettingsService _settings;
    private readonly ILogger<FaceLookEditorModel> _logger;
    private readonly LatestValueSender<JsonObject> _sender;
    private readonly IDisposable _pendingFlush;
    private readonly string _sourceName;
    private readonly string _filterName;

    private FaceLook _look;
    private double _steadiness;
    private double _rate;
    private bool _holdBack;
    private bool _enabled;
    private bool _disabledByCompare;
    private bool _comparing;
    private Task _comparison = Task.CompletedTask;
    private Task<Task>? _comparisonToStart;
    private List<FaceLookSavedEntry> _saved = [];
    private FaceLookPreset? _activePreset;
    private string? _activeSavedId;
    private string? _feedback;
    private JsonObject _applied;
    private string? _problem;
    private string? _pushProblem;
    private FaceLookNameMode _nameMode;
    private string? _renameId;
    private string _nameText = "";
    private string? _nameProblem;
    private FaceLookFocus _focus;
    private string? _focusSavedId;
    private int _depth;
    private readonly List<Action> _outbox = [];
    private bool _libraryDirty;

    internal FaceLookEditorModel(
        IObsStudio studio,
        IFaceLookLibrary library,
        EngineChanges changes,
        FaceLookLibraryChanges libraryChanges,
        IUndoHistory history,
        ISettingsService settings,
        ILogger<FaceLookEditorModel> logger,
        string sourceName,
        string filterName,
        JsonElement settingsJson,
        bool enabled,
        string uid)
        : base(default!, ReferenceEqualityComparer.Instance)
    {
        _studio = studio;
        _library = library;
        _changes = changes;
        _libraryChanges = libraryChanges;
        _names = new(library, FaceLook.CleanName, FaceLook.MaxNameLength,
            new(FaceLookWords.NeedsName, FaceLookWords.NameTooLong, FaceLookWords.NameTaken, FaceLookWords.LibraryFull));
        _history = history;
        _settings = settings;
        _logger = logger;
        _sourceName = sourceName;
        _filterName = filterName;
        Uid = uid;
        _look = FaceLookFilter.LookFrom(settingsJson);
        _steadiness = FaceLookFilter.SteadinessFrom(settingsJson);
        _rate = FaceLookFilter.RateFrom(settingsJson);
        _holdBack = FaceLookFilter.HoldBackFrom(settingsJson);
        _enabled = enabled;
        _applied = FaceLookFilter.Settings(_look, _steadiness, _rate, _holdBack);
        _sender = new LatestValueSender<JsonObject>(SendAsync, OnSendFailed);
        // Undo waits for the look still on its way to the engine, so it can never be put back over the undone one.
        _pendingFlush = _history.AddPendingFlush(_sender.FlushAsync);
        _library.Changed += OnLibraryChanged;
        _changes.LookReplayed += OnLookReplayed;
        RebuildSaved();
        RefreshActive();

        // The first snapshot needs every field above. Each later one is a new state too, so every change redraws.
        UpdateQuietly(_ => Snapshot());
    }

    /// <summary>Called with every new set of settings, so the list around the editor can keep up without redrawing.</summary>
    public Action<JsonObject>? SettingsChanged { get; set; }

    /// <summary>Called when the filter is switched off or on here, to compare.</summary>
    public Action<bool>? EnabledChanged { get; set; }

    /// <summary>Prefix of every element id in this editor, so two editors on one page don't clash.</summary>
    public string Uid { get; }

    private bool BuiltIn => _settings.Current.UsesBuiltInEngine();

    private string Describe(Exception ex) => ObsErrors.Describe(ex, BuiltIn);

    private FaceLookEditorState Snapshot() => new(
        _look.Clone(),
        _steadiness,
        _rate,
        _holdBack,
        _enabled,
        _disabledByCompare,
        _saved,
        _activePreset,
        _activeSavedId,
        _feedback,
        _problem ?? _pushProblem,
        _nameMode,
        _nameText,
        _nameProblem,
        _nameMode == FaceLookNameMode.Save && _library.NameExists(_nameText) ? FaceLookWords.WillReplace(FaceLook.CleanName(_nameText)) : "",
        _library.LoadWarning,
        _library.IsFull,
        _library.Looks.Count);

    /// <summary>Runs one change under the lock, then tells the page. Work the library announced meanwhile is applied afterwards.</summary>
    private void Run(Action change)
    {
        Action[] notices = [];
        Task<Task>? comparison = null;
        bool outermost;
        try
        {
            lock (Gate)
            {
                _depth++;
                try
                {
                    change();
                }
                finally
                {
                    _depth--;
                    if (_depth == 0) (comparison, _comparisonToStart) = (_comparisonToStart, null);
                }

                outermost = _depth == 0;
                if (outermost && _libraryDirty)
                {
                    _libraryDirty = false;
                    RebuildSaved();
                    RefreshActive();
                }

                UpdateQuietly(_ => Snapshot());
                if (outermost && _outbox.Count > 0)
                {
                    notices = [.. _outbox];
                    _outbox.Clear();
                }
            }
        }
        finally
        {
            // A comparison the change claimed starts as soon as the lock is let go, before anyone is told, even when the
            // change failed: until it has run, nothing else can compare and the effect can't be put back.
            comparison?.RunSynchronously(TaskScheduler.Default);
        }

        // Nothing outside the model is called while the lock is held: a handler may read State, or take its own locks.
        if (!outermost)
        {
            return;
        }

        foreach (var notice in notices)
        {
            notice();
        }

        RaiseChanged();
    }

    /// <summary>What the page should focus after it has drawn. Asking clears it.</summary>
    public (FaceLookFocus Target, string? SavedId) TakeFocus()
    {
        lock (Gate)
        {
            var taken = (_focus, _focusSavedId);
            _focus = FaceLookFocus.None;
            return taken;
        }
    }

    /// <summary>The effects list switched this effect on or off while the editor is open; that choice wins over "Show without".</summary>
    public void FollowList(bool enabled)
    {
        lock (Gate)
        {
            if (_comparing || enabled == _enabled)
            {
                return;
            }
        }

        Run(() =>
        {
            if (!_comparing && enabled != _enabled)
            {
                _enabled = enabled;
                _disabledByCompare = false;
            }
        });
    }

    // ---- Sending the look to the engine -------------------------------------------------------------------------

    /// <summary>Every change comes through here: it goes to the engine (the newest wins), and quietly to the list around the editor.</summary>
    private void Push()
    {
        var settings = FaceLookFilter.Settings(_look, _steadiness, _rate, _holdBack);
        _applied = (JsonObject)settings.DeepClone();
        _sender.Post(settings);
        _outbox.Add(() => SettingsChanged?.Invoke(settings));
        RefreshActive();
        if (_disabledByCompare && !_comparing)
        {
            _comparisonToStart = ClaimComparisonLocked(true);
        }
    }

    /// <summary>A change she made by hand. Changes to the same setting in a row become one entry in the history.</summary>
    private void Edited(string field)
    {
        _feedback = null;
        Commit(HistoryWords.ChangedLook, field);
    }

    /// <summary>Sends the look and records the change from the one sent before, so Undo and Redo anywhere in the app can step it.</summary>
    private void Commit(string description, string? field)
    {
        _problem = null;
        var before = _applied;
        Push();
        if (!JsonNode.DeepEquals(before, _applied))
        {
            _changes.RecordLookEdit(_sourceName, _filterName, before, _applied, description, field);
        }
    }

    /// <summary>Undo or Redo set a look back (from here, the main window or Ctrl+Z): show it and keep the list around in step.</summary>
    private void OnLookReplayed(object? sender, LookReplayedEventArgs e)
    {
        if (e.Source != _sourceName || e.Effect != _filterName)
        {
            return;
        }

        Run(() =>
        {
            if (IsClosed)
            {
                return;
            }

            var settings = e.Settings;
            var element = JsonSerializer.SerializeToElement(settings);
            _look = FaceLookFilter.LookFrom(element);
            _steadiness = FaceLookFilter.SteadinessFrom(element);
            _rate = FaceLookFilter.RateFrom(element);
            _holdBack = FaceLookFilter.HoldBackFrom(element);
            _applied = (JsonObject)settings.DeepClone();
            _problem = null;
            _feedback = null;
            _outbox.Add(() => SettingsChanged?.Invoke(settings));
            RefreshActive();
        });
    }

    private async Task SendAsync(JsonObject settings)
    {
        await _studio.SetSourceFilterSettingsAsync(_sourceName, _filterName, settings).ConfigureAwait(false);
        bool had;
        lock (Gate) had = _pushProblem is not null;
        if (had)
        {
            Run(() => _pushProblem = null);
        }
    }

    private void OnSendFailed(Exception exception)
    {
        _logger.LogInformation(exception, "A makeup change could not be sent to the video engine.");
        Run(() =>
        {
            if (!IsClosed)
            {
                _pushProblem = FaceLookWords.CantChange + " " + Describe(exception);
            }
        });
    }

    private void RefreshActive()
    {
        var probe = _look.Clone();
        _activePreset = null;
        foreach (var preset in FaceLookPresets.All)
        {
            probe.Who = preset.Look.Who;
            if (preset.Look.SameSettingsAs(probe))
            {
                _activePreset = preset;
                break;
            }
        }

        _activeSavedId = _saved.FirstOrDefault(s => s.Look.SameSettingsAs(_look))?.Id;
    }

    // ---- Settings --------------------------------------------------------------------------------------------

    public void ChangeStrength(int percent) => Run(() =>
    {
        _look.Intensity = percent / 100.0;
        Edited("strength");
    });

    public void ChangeSteadiness(int percent) => Run(() =>
    {
        _steadiness = FaceLookFilter.CleanSteadiness(percent / 100.0);
        Edited("steadiness");
    });

    public void ChangeRate(int perSecond) => Run(() =>
    {
        _rate = FaceLookFilter.CleanRate(perSecond);
        Edited("rate");
    });

    public void ChangeHoldBack(bool holdBack) => Run(() =>
    {
        _holdBack = holdBack;
        Edited("holdBack");
    });

    public void ChangeWho(FaceLookWho who) => Run(() =>
    {
        if (!Enum.IsDefined(who)) return;
        _look.Who = who;
        Edited("who");
    });

    public void ToggleFeature(FaceLookFeature feature, bool on) => Run(() =>
    {
        _look.SetOn(feature, on);
        Edited("on:" + feature.Key);
    });

    public void ChangeNumber(FaceLookField field, int percent) => Run(() =>
    {
        _look.SetNumber(field, percent / 100.0);
        Edited(field.Key);
    });

    public void ChangeText(FaceLookField field, string? value) => Run(() =>
    {
        if (_look.SetText(field, value))
        {
            Edited(field.Key);
        }
    });

    // ---- Ready-made and saved looks -----------------------------------------------------------------------------

    public void UsePreset(FaceLookPreset preset) => Run(() =>
    {
        var who = _look.Who;
        _look.CopyFrom(preset.Look);
        _look.Who = who;
        Commit(HistoryWords.UsedLook(preset.Name), null);
        Say(FaceLookWords.Used(preset.Name));
    });

    public void UseSaved(FaceLookSavedEntry entry) => Run(() =>
    {
        _look.CopyFrom(entry.Look);
        Commit(HistoryWords.UsedLook(entry.Name), null);
        Say(FaceLookWords.Used(entry.Name));
    });

    public void StartAgain() => Run(() =>
    {
        if (FaceLookPresets.Create(FaceLookFilter.StarterPreset) is not { } natural)
        {
            return;
        }

        var who = _look.Who;
        _look.CopyFrom(natural);
        _look.Who = who;
        Commit(HistoryWords.StartedLookAgain, null);
        Say(FaceLookWords.StartedAgain);
    });

    public void SwitchEverythingOff() => Run(() =>
    {
        foreach (var feature in FaceLookSchema.Features)
        {
            _look.SetOn(feature, false);
        }

        _look.Name = "";
        Commit(HistoryWords.SwitchedLookOff, null);
        Say(FaceLookWords.SwitchedOff);
    });

    private void RebuildSaved() => _saved = _library.Looks.Select(s => new FaceLookSavedEntry(s.Id, s.Name, s.ToLook())).ToList();

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        lock (Gate)
        {
            if (IsClosed)
            {
                return;
            }

            // Saving or renaming announces itself while the command is still running; it's applied once that finishes.
            if (_depth > 0)
            {
                _libraryDirty = true;
                return;
            }
        }

        Run(() =>
        {
            RebuildSaved();
            RefreshActive();
        });
    }

    /// <summary>Runs one choice from a saved look's menu (<see cref="SavedMenu"/>).</summary>
    public void PickMenu(string key) => Run(() =>
    {
        if (SavedMenu.Read(key) is not (var pick, var id))
        {
            return;
        }

        if (_saved.FirstOrDefault(s => s.Id == id) is not { } entry)
        {
            _problem = FaceLookWords.NotThere;
            return;
        }

        switch (pick)
        {
            case SavedPick.Use:
                _look.CopyFrom(entry.Look);
                Commit(HistoryWords.UsedLook(entry.Name), null);
                Say(FaceLookWords.Used(entry.Name));
                break;
            case SavedPick.Rename:
                OpenRenameCore(entry);
                break;
            case SavedPick.Delete:
                DeleteSaved(entry);
                break;
        }
    });

    private void DeleteSaved(FaceLookSavedEntry entry)
    {
        if (_libraryChanges.Delete(entry.Id) is not { } removed)
        {
            _problem = FaceLookWords.NotThere;
            return;
        }

        _problem = null;
        Say(FaceLookWords.Deleted(removed.Name));
    }

    // ---- Naming a look --------------------------------------------------------------------------------------------

    public void OpenSave() => Run(() =>
    {
        _problem = null;
        _nameMode = FaceLookNameMode.Save;
        _renameId = null;
        _nameText = _look.Name;
        _nameProblem = null;
        _focus = FaceLookFocus.Name;
    });

    private void OpenRenameCore(FaceLookSavedEntry entry)
    {
        _problem = null;
        _nameMode = FaceLookNameMode.Rename;
        _renameId = entry.Id;
        _nameText = entry.Name;
        _nameProblem = null;
        _focus = FaceLookFocus.Name;
    }

    public void ChangeName(string? value) => Run(() =>
    {
        _nameText = value ?? "";
        _nameProblem = null;
    });

    public void CloseName() => Run(CloseNameCore);

    private void CloseNameCore()
    {
        var renamed = _nameMode == FaceLookNameMode.Rename ? _renameId : null;
        _nameMode = FaceLookNameMode.None;
        _renameId = null;
        _nameProblem = null;
        _focusSavedId = renamed;
        _focus = renamed is null ? FaceLookFocus.SaveButton : FaceLookFocus.Saved;
    }

    public void SubmitName() => Run(() =>
    {
        var renaming = _nameMode == FaceLookNameMode.Rename;
        if (_names.Check(_nameText, renaming ? _renameId : null) is { } problem)
        {
            _nameProblem = problem;
            return;
        }

        var name = FaceLook.CleanName(_nameText);
        if (renaming)
        {
            RenameSaved(name);
        }
        else
        {
            SaveLook(name);
        }
    });

    private void SaveLook(string name)
    {
        var copy = _look.Clone();
        copy.Name = name;
        if (_libraryChanges.Save(copy) is not { } saved)
        {
            _nameProblem = FaceLookWords.LibraryFull(_library.Looks.Count);
            return;
        }

        _look.Name = saved.Name;
        CloseNameCore();
        Push();
        Say(FaceLookWords.Saved(saved.Name));
    }

    private void RenameSaved(string name)
    {
        var id = _renameId;
        if (id is null || !_libraryChanges.Rename(id, name))
        {
            _nameProblem = id is not null && _library.Looks.Any(l => l.Id == id) ? FaceLookWords.NameTaken : FaceLookWords.NotThere;
            return;
        }

        var renamed = _library.Looks.FirstOrDefault(l => l.Id == id)?.Name ?? name;
        if (id == _activeSavedId)
        {
            _look.Name = renamed;
            Push();
        }

        CloseNameCore();
        Say(FaceLookWords.Renamed(renamed));
    }

    // ---- Files ----------------------------------------------------------------------------------------------------

    /// <summary>Opens a look from a file. <paramref name="pickFile"/> asks her which one (title, filter) and returns null if she cancels.</summary>
    public async Task ImportAsync(Func<string, string, Task<string?>> pickFile)
    {
        Run(() => _problem = null);
        string? path;
        try
        {
            path = await pickFile("Open a makeup look", FaceLookFiles.PickerFilter);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "The makeup look file picker failed.");
            Run(() => _problem = FaceLookWords.FileCantOpen);
            return;
        }

        if (path is null)
        {
            return;
        }

        Run(() =>
        {
            if (!FaceLookFiles.TryRead(path, out var look, out var problem) || look is null)
            {
                _problem = problem;
                return;
            }

            using var group = _history.BeginGroup(FaceLookLibraryChanges.Area, HistoryWords.OpenedLook(look.Name));
            var added = _libraryChanges.Add(look);
            _look.CopyFrom(look);
            Commit(HistoryWords.UsedLook(look.Name), null);
            if (added is null)
            {
                _problem = FaceLookWords.LibraryFull(_library.Looks.Count);
                Say(FaceLookWords.Used(look.Name));
                return;
            }

            Say(FaceLookWords.Opened(added.Name));
        });
    }

    /// <summary>Saves the look to a file. <paramref name="pickFile"/> asks her where (title, filter, suggested name) and returns null if she cancels.</summary>
    public async Task ExportAsync(Func<string, string, string, Task<string?>> pickFile)
    {
        FaceLook look;
        lock (Gate)
        {
            _problem = null;
            look = _look.Clone();
        }

        string? path;
        try
        {
            path = await pickFile("Save this look", FaceLookFiles.PickerFilter, FaceLookFiles.SuggestedFileName(look));
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "The makeup look file picker failed.");
            Run(() => _problem = FaceLookWords.CantSaveFile);
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        Run(() =>
        {
            try
            {
                FaceLookFiles.Write(path, _look);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogInformation(ex, "A makeup look could not be written to a file.");
                _problem = FaceLookWords.CantSaveFile;
                return;
            }

            Say(FaceLookWords.Exported(_look.Name.Length > 0 ? _look.Name : Path.GetFileNameWithoutExtension(path)));
        });
    }

    // ---- Messages ---------------------------------------------------------------------------------------------------

    private void Say(string text) => _feedback = text;

    public void DismissFeedback() => Run(() =>
    {
        _feedback = null;
        _focus = FaceLookFocus.Feedback;
    });

    // ---- Comparing --------------------------------------------------------------------------------------------------

    public Task ToggleCompareAsync()
    {
        Task<Task> start;
        Task comparison;
        lock (Gate)
        {
            if (_comparing)
            {
                return Task.CompletedTask;
            }

            _problem = null;
            start = ClaimComparisonLocked(_disabledByCompare);
            comparison = _comparison;
        }

        start.RunSynchronously(TaskScheduler.Default);
        return comparison;
    }

    /// <summary>
    /// Under <see cref="PageModel{TState}.Gate"/>: makes the one comparison, switching the effect to <paramref name="next"/>.
    /// The caller starts it once the lock is let go, because it asks the engine and tells the page and the list.
    /// </summary>
    private Task<Task> ClaimComparisonLocked(bool next)
    {
        _comparing = true;
        var start = new Task<Task>(() => CompareAsync(next));
        _comparison = start.Unwrap();
        return start;
    }

    private async Task CompareAsync(bool next)
    {
        string? problem = null;
        try
        {
            await _studio.SetSourceFilterEnabledAsync(_sourceName, _filterName, next).ConfigureAwait(false);
            Run(() =>
            {
                _enabled = next;
                _disabledByCompare = !next;
            });
            EnabledChanged?.Invoke(next);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Comparing the makeup look with and without failed.");
            problem = FaceLookWords.CantCompare + " " + Describe(ex);
        }

        Run(() =>
        {
            if (problem is not null)
            {
                _problem = problem;
            }

            _comparing = false;
        });
    }

    /// <summary>
    /// Puts the effect back on if "Show without" left it off, once the newest settings have reached the engine. The effects
    /// window calls this before it closes, so whatever reads the effect next (the Makeup switch on Go Live and Record) finds
    /// it as it really is. It runs again when the editor goes away, so a comparison never leaves the effect off.
    /// </summary>
    public async Task RestoreAfterCompareAsync()
    {
        try
        {
            Task comparison;
            lock (Gate) comparison = _comparison;
            await comparison.ConfigureAwait(false);
            await _sender.FlushAsync().ConfigureAwait(false);

            bool off;
            lock (Gate) off = _disabledByCompare;
            if (off)
            {
                await _studio.SetSourceFilterEnabledAsync(_sourceName, _filterName, true).ConfigureAwait(false);
                Run(() =>
                {
                    _enabled = true;
                    _disabledByCompare = false;
                });
                EnabledChanged?.Invoke(true);
            }
        }
        catch (Exception ex)
        {
            // The effect may have been removed or the engine stopped; there is nothing left to put back.
            _logger.LogDebug(ex, "The makeup effect could not be put back on after comparing.");
        }

        Run(() => { });
    }

    public async ValueTask DisposeAsync()
    {
        if (!Close())
        {
            return;
        }

        _library.Changed -= OnLibraryChanged;
        _changes.LookReplayed -= OnLookReplayed;
        _pendingFlush.Dispose();
        await RestoreAfterCompareAsync().ConfigureAwait(false);
    }
}
