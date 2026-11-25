using System.Globalization;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What the panel is told by the page around it.</summary>
public sealed record ArrangeParameters(
    string? SceneName,
    LayoutPicture Picture,
    LayoutSelection Selection,
    bool KeepShape,
    bool Snap,
    bool ShowSafeZone,
    bool BuiltIn)
{
    public static ArrangeParameters Initial { get; } = new(null, LayoutPicture.Main, LayoutSelection.None, true, true, false, false);

    public bool IsTikTok => Picture == LayoutPicture.TikTok;
}

/// <summary>One of the four exact-number boxes (left, top, width, height).</summary>
public sealed record ArrangeExactField(string Name, string Label, bool IsSize, Func<ObsBox, double> Read, Func<ObsBox, double, ObsBox> Write);

/// <summary>What the panel remembers between renders (the scene, the next undo and redo, what it just said, the naming dialog).</summary>
public sealed record ArrangeToolsState(
    ObsScene? Scene,
    ArrangeContext Context,
    TikTokLayoutView? View,
    string? TikTokProblem,
    HistoryItem? Undo,
    HistoryItem? Redo,
    bool MoreLayouts,
    bool MoreSaved,
    string? Error,
    string Message,
    bool Shown,
    string LastSaid,
    bool FocusHeading,
    bool Naming,
    SavedLayout? Renaming,
    string NamingInitial,
    string? NamingIntro)
{
    public static ArrangeToolsState Initial { get; } =
        new(null, new ArrangeContext(1920, 1080), null, null, null, null, false, false, null, "", false, "", false, false, null, "", null);
}

/// <summary>
/// The arrange panel's logic: every change goes through the layout history one at a time, crop sliders, My layouts and
/// the naming dialog. The panel only draws it. <see cref="Changed"/> can arrive on any thread.
/// </summary>
public sealed class ArrangeToolsModel : IDisposable
{
    private const long RefreshEveryMs = 125;

    private readonly IObsStudio _obs;
    private readonly ILayoutHistory _history;
    private readonly IUndoHistory _globalHistory;
    private readonly ILayoutLibrary _library;
    private readonly LayoutLibraryChanges _libraryChanges;
    private readonly ITikTokLayout _tikTok;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ArrangeToolsModel> _logger;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly LatestValueSender<CropChange> _cropSender;
    private readonly IDisposable _pendingFlush;
    private ArrangeParameters _parameters = ArrangeParameters.Initial;
    private ArrangeToolsState _state = ArrangeToolsState.Initial;
    private CropSession? _crop;
    private bool _parametersSet;
    private string? _renderedScene;
    private LayoutPicture _renderedPicture;
    private LayoutSelection _renderedSelection = LayoutSelection.None;
    private bool _renderedSafeZone;
    private bool _renderedSnap = true;
    private bool _renderedKeepShape = true;
    private bool _renderedBuiltIn;
    private long? _lastRefresh;
    private bool _refreshQueued;
    private int _readVersion;
    private int _peekVersion;
    private string? _saveScene;
    private HashSet<int> _saveIds = [];
    private bool _disposed;

    public ArrangeToolsModel(
        IObsStudio obs,
        ILayoutHistory history,
        IUndoHistory globalHistory,
        ILayoutLibrary library,
        LayoutLibraryChanges libraryChanges,
        ITikTokLayout tikTok,
        ISettingsService settings,
        TimeProvider time,
        ILogger<ArrangeToolsModel> logger)
    {
        _obs = obs;
        _history = history;
        _globalHistory = globalHistory;
        _library = library;
        _libraryChanges = libraryChanges;
        _tikTok = tikTok;
        _settings = settings;
        _time = time;
        _logger = logger;
        _cropSender = new LatestValueSender<CropChange>(
            change => change.Picture == LayoutPicture.TikTok
                ? _tikTok.ApplyAsync(change.SceneName, [new TikTokItemChange(change.ItemId) { Transform = change.Transform }])
                : _obs.SetTransformAsync(change.SceneName, change.ItemId, change.Transform),
            ex =>
            {
                _logger.LogWarning(ex, "A crop change could not be sent.");
                if (!_disposed) Apply(s => s with { Error = ArrangeToolsWords.Failed(ArrangeToolsWords.CouldntCrop, Describe(ex)) });
            });
        _pendingFlush = _history.AddPendingFlush(_cropSender.FlushAsync);
        _obs.StateChanged += OnStudioChanged;
        _tikTok.Changed += OnStudioChanged;
        _history.Changed += OnHistoryChanged;
        _globalHistory.Changed += OnHistoryChanged;
        _library.Changed += OnLibraryChanged;
    }

    /// <summary>Raised when the panel should draw again. Can arrive on any thread.</summary>
    public event EventHandler? Changed;

    public ArrangeToolsState State
    {
        get { lock (_lock) return _state; }
    }

    public ArrangeParameters Parameters
    {
        get { lock (_lock) return _parameters; }
    }

    /// <summary>True while a crop is still being made (its slider values show instead of the scene's).</summary>
    public bool HasCrop
    {
        get { lock (_lock) return _crop is not null; }
    }

    private LayoutSelection Current => Parameters.Selection ?? LayoutSelection.None;

    /// <summary>
    /// Takes in what the page says. Returns true when nothing here changed, so the panel can skip drawing again.
    /// </summary>
    public bool SetParameters(ArrangeParameters next)
    {
        lock (_lock) _parameters = next;
        var first = !_parametersSet;
        _parametersSet = true;
        var current = next.Selection ?? LayoutSelection.None;
        var sceneChanged = first || !string.Equals(_renderedScene, next.SceneName, StringComparison.Ordinal) || _renderedPicture != next.Picture;
        var selectionChanged = _renderedSelection != current;
        var skip = false;
        if (sceneChanged)
        {
            FinishCrop();
            _renderedScene = next.SceneName;
            _renderedPicture = next.Picture;
            Apply(s => s with { MoreLayouts = false, MoreSaved = false }, notify: false);
            ClearFeedback(notify: false);
            ReadState(notify: false);
            Peek(notify: false);
        }
        else if (selectionChanged)
        {
            ClearFeedback(notify: false);
            Apply(s => s with { MoreLayouts = false }, notify: false);
            if (CropItemId is { } cropItem && cropItem != current.Primary) FinishCrop();
        }
        else if (_renderedSafeZone == next.ShowSafeZone && _renderedSnap == next.Snap && _renderedKeepShape == next.KeepShape && _renderedBuiltIn == next.BuiltIn)
        {
            skip = true; // The page re-rendered for something else; nothing here changed.
        }

        _renderedSelection = current;
        _renderedSafeZone = next.ShowSafeZone;
        _renderedSnap = next.Snap;
        _renderedKeepShape = next.KeepShape;
        _renderedBuiltIn = next.BuiltIn;
        return skip;
    }

    /// <summary>True once, after something asked for the keyboard to stay in the panel (a button went away).</summary>
    public bool TakeFocusRequest()
    {
        lock (_lock)
        {
            var asked = _state.FocusHeading;
            if (asked) _state = _state with { FocusHeading = false };
            return asked;
        }
    }

    public void DismissError() => Apply(s => s with { Error = null });

    public void ToggleMoreLayouts() => Apply(s => s with { MoreLayouts = !s.MoreLayouts });

    public void ToggleMoreSaved() => Apply(s => s with { MoreSaved = !s.MoreSaved });

    // ---- Reading ----

    private string Describe(Exception exception) => ObsErrors.Describe(exception, _settings.Current.UsesBuiltInEngine());

    /// <summary>TikTok's picture of this scene, as the TikTok service has it now, when it can be arranged.</summary>
    private TikTokLayoutView? CurrentView()
    {
        var p = Parameters;
        return p.IsTikTok && _tikTok.View is { WholePicture: false } view && string.Equals(view.SceneName, p.SceneName, StringComparison.Ordinal) ? view : null;
    }

    /// <summary>The scene as it is now in the picture being arranged.</summary>
    private ObsScene? CurrentScene() => Parameters.IsTikTok ? CurrentView()?.Scene : _obs.State.FindScene(Parameters.SceneName);

    private ArrangeContext CurrentContext(ObsScene? scene) =>
        Parameters.IsTikTok ? TikTokContext(CurrentView()) : ArrangePresenter.ContextFor(_obs.State, scene);

    private static ArrangeContext TikTokContext(TikTokLayoutView? view) =>
        view is { Width: > 0, Height: > 0 } ? new ArrangeContext(view.Width, view.Height) : new ArrangeContext(ObsVerticalLayout.CanvasWidth, ObsVerticalLayout.CanvasHeight);

    /// <summary>Reads the scene again. True when anything the panel shows may have changed.</summary>
    private bool ReadState(bool notify = true)
    {
        // Reads can overlap (the pool and the UI thread), so only the newest one started may be applied.
        int version;
        lock (_lock) version = ++_readVersion;
        var p = Parameters;
        var tikTokView = p.IsTikTok && _tikTok.View is { } v && string.Equals(v.SceneName, p.SceneName, StringComparison.Ordinal) ? v : null;
        var problem = p.IsTikTok && string.Equals(_tikTok.Editing, p.SceneName, StringComparison.Ordinal) ? _tikTok.Problem : null;
        ObsScene? scene;
        ArrangeContext context;
        if (p.IsTikTok)
        {
            scene = tikTokView is { WholePicture: false } ? tikTokView.Scene : null;
            context = TikTokContext(tikTokView);
        }
        else
        {
            var state = _obs.State;
            scene = state.FindScene(p.SceneName);
            context = ArrangePresenter.ContextFor(state, scene);
        }

        var changed = false;
        Apply(s =>
        {
            if (version != _readVersion) return s;
            changed = !ReferenceEquals(scene, s.Scene) || context != s.Context || !ReferenceEquals(tikTokView, s.View) || problem != s.TikTokProblem;
            return changed ? s with { Scene = scene, Context = context, View = tikTokView, TikTokProblem = problem } : s;
        }, notify: false);
        if (changed && notify) RaiseChanged();
        return changed;
    }

    private bool Peek(bool notify = true)
    {
        int version;
        lock (_lock) version = ++_peekVersion;
        var undo = _globalHistory.NextUndo;
        var redo = _globalHistory.NextRedo;
        var changed = false;
        Apply(s =>
        {
            if (version != _peekVersion) return s;
            changed = undo != s.Undo || redo != s.Redo;
            return changed ? s with { Undo = undo, Redo = redo } : s;
        }, notify: false);
        if (changed && notify) RaiseChanged();
        return changed;
    }

    // Dragging sends many changes a second; the panel keeps up at most 8 times a second (first and last always shown).
    private void OnStudioChanged(object? sender, EventArgs e) => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        TimeSpan wait;
        lock (_lock)
        {
            if (_disposed || _refreshQueued) return;
            wait = _lastRefresh is { } last ? TimeSpan.FromMilliseconds(RefreshEveryMs) - _time.GetElapsedTime(last) : TimeSpan.Zero;
            if (wait > TimeSpan.Zero) _refreshQueued = true;
        }

        if (wait > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(wait, _time).ConfigureAwait(false);
            }
            finally
            {
                lock (_lock) _refreshQueued = false;
            }

            if (_disposed) return;
        }

        lock (_lock) _lastRefresh = _time.GetTimestamp();
        ReadState();
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (!_disposed) Peek();
    }

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        if (!_disposed) RaiseChanged();
    }

    // ---- What the panel says ----

    /// <summary>Said to screen readers only; the picture shows what happened.</summary>
    private void Announce(string text) => Say(text, shown: false);

    /// <summary>Shown under the switches (and said to screen readers), for when nothing visible happened.</summary>
    private void Show(string text) => Say(text, shown: true);

    // The same words twice in a row would not be read again, so the second time gets an invisible space.
    private void Say(string text, bool shown) => Apply(s =>
    {
        var message = text == s.LastSaid ? text + "\u00A0" : text;
        return s with { Message = message, LastSaid = message, Shown = shown };
    });

    private void ClearFeedback(bool notify = true) => Apply(s => s with { Message = "", Shown = false, Error = null }, notify);

    private void SetError(string failure, Exception ex)
    {
        _logger.LogWarning(ex, "{Failure}", failure);
        if (!_disposed) Apply(s => s with { Error = ArrangeToolsWords.Failed(failure, Describe(ex)) });
    }

    private void RequestFocus() => Apply(s => s with { FocusHeading = true });

    // ---- Changes. One at a time, each planned from the scene as it is when its turn comes. ----

    private async Task ChangeAsync(Func<ObsScene?, ArrangeContext, LayoutSelection, LayoutChange?> plan, string failure, string? nothing = null)
    {
        var selection = Current;
        await _changes.WaitAsync();
        try
        {
            if (_disposed) return;
            ClearFeedback();
            var scene = CurrentScene();
            var quiet = nothing ?? ArrangePresenter.NothingDone(scene, selection);
            if (plan(scene, CurrentContext(scene), selection) is not { } change)
            {
                if (quiet.Length > 0) Show(quiet);
                return;
            }

            if (await _history.ChangeAsync(change with { Picture = Parameters.Picture }))
            {
                Announce(change.Description);
            }
            else if (quiet.Length > 0)
            {
                Show(nothing ?? ArrangeToolsWords.AlreadyDone);
            }
        }
        catch (Exception ex)
        {
            SetError(failure, ex);
        }
        finally
        {
            _changes.Release();
            if (!_disposed) ReadState();
        }
    }

    public Task RunAsync(ArrangeCommand command)
    {
        if (Parameters.IsTikTok && ArrangePresenter.ChangesOrder(command))
        {
            Show(ArrangeToolsWords.TikTokOrder);
            return Task.CompletedTask;
        }

        return ChangeAsync((scene, context, selection) => ArrangePresenter.Plan(command, scene, selection, context), ArrangeToolsWords.CouldntChange);
    }

    public Task ApplyPresetAsync(LayoutChoice choice) =>
        ChangeAsync((scene, context, selection) => ArrangePresenter.PlanPreset(choice.Preset, choice.Title, scene, selection, context), ArrangeToolsWords.CouldntMove);

    public Task PickFitAsync(FitModeChoice choice, ObsFitMode? shared) => choice.Mode == shared ? Task.CompletedTask : RunAsync(choice.Command);

    public Task SetAnchorAsync(int alignment) =>
        ChangeAsync((scene, _, selection) => ArrangePresenter.PlanBoxAlignment(alignment, scene, selection), ArrangeToolsWords.CouldntMoveInBox);

    public Task RemoveCropAsync()
    {
        FinishCrop();
        return RunAsync(ArrangeCommand.RemoveCrop);
    }

    public Task SetExactAsync(int id, ArrangeExactField exact, string? text)
    {
        if (!TryReadNumber(text, out var number))
        {
            Show(ArrangeToolsWords.TypeANumber);
            return Task.CompletedTask;
        }

        var keepShape = Parameters.KeepShape;
        return ChangeAsync((scene, _, _) =>
        {
            var item = scene?.Items.FirstOrDefault(i => i.Id == id);
            if (item is null || !ObsLayoutMath.TryGetBox(item.Transform, out var box)) return null;
            var value = exact.IsSize ? Math.Clamp(number, ObsLayoutMath.MinimumSize, 100000) : Math.Clamp(number, -100000, 100000);
            var next = exact.Write(box, value);
            if (exact.IsSize && keepShape && box.Width > 0 && box.Height > 0)
            {
                // Same shape: both sides grow or shrink together, from the top-left corner.
                var factor = exact.Name == "width" ? next.Width / box.Width : next.Height / box.Height;
                factor = Math.Max(factor, Math.Max(ObsLayoutMath.MinimumSize / box.Width, ObsLayoutMath.MinimumSize / box.Height));
                next = box with { Width = box.Width * factor, Height = box.Height * factor };
            }

            return ArrangePresenter.PlanBox(next, scene, LayoutSelection.One(id));
        }, ArrangeToolsWords.CouldntMove, nothing: "");
    }

    public Task SetTurnAsync(int id, string? text)
    {
        if (!TryReadNumber(text, out var degrees))
        {
            Show(ArrangeToolsWords.TypeANumber);
            return Task.CompletedTask;
        }

        degrees = Math.Clamp(degrees, -360, 360);
        return ChangeAsync((scene, _, _) => ArrangePresenter.PlanRotation(degrees, scene, LayoutSelection.One(id)), ArrangeToolsWords.CouldntTurn, nothing: "");
    }

    private static bool TryReadNumber(string? text, out double number) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    public Task UndoAsync() => StepAsync(redo: false);

    public Task RedoAsync() => StepAsync(redo: true);

    private async Task StepAsync(bool redo)
    {
        await _changes.WaitAsync();
        try
        {
            if (_disposed) return;
            ClearFeedback();
            FinishCrop();
            var result = redo ? await _globalHistory.RedoAsync() : await _globalHistory.UndoAsync();
            if (result.Done) Announce(redo ? ArrangeToolsWords.Redone(result.Description) : ArrangeToolsWords.Undone(result.Description));
            else Show(result.Blocked ?? (redo ? ArrangeToolsWords.NothingToRedo : ArrangeToolsWords.NothingToUndo));
        }
        catch (Exception ex)
        {
            SetError(redo ? ArrangeToolsWords.CouldntRedo : ArrangeToolsWords.CouldntUndo, ex);
        }
        finally
        {
            _changes.Release();
            if (!_disposed)
            {
                ReadState();
                Peek();
            }
        }
    }

    public async Task UnlockAsync()
    {
        if (Parameters.SceneName is not { } sceneName) return;
        var selection = Current;
        await _changes.WaitAsync();
        try
        {
            if (_disposed) return;
            ClearFeedback();
            var locked = ArrangePresenter.Picked(_obs.State.FindScene(sceneName), selection).Where(i => i.Locked).ToList();
            foreach (var item in locked)
            {
                await _obs.SetItemLockedAsync(sceneName, item.Id, false);
            }

            if (locked.Count > 0)
            {
                Announce(locked.Count == 1 ? ArrangeToolsWords.Unlocked(locked[0].SourceName) : ArrangeToolsWords.UnlockedThem);
                RequestFocus(); // The Unlock button goes away; keep the keyboard in the panel.
            }
        }
        catch (Exception ex)
        {
            SetError(ArrangeToolsWords.CouldntUnlock, ex);
        }
        finally
        {
            _changes.Release();
            if (!_disposed) ReadState();
        }
    }

    /// <summary>Hides the picked things on TikTok, or shows them there again. A switch like the eye, so not in Undo.</summary>
    public async Task ToggleTikTokAsync()
    {
        var selection = Current;
        await _changes.WaitAsync();
        try
        {
            if (_disposed) return;
            ClearFeedback();
            if (ArrangePresenter.PlanTikTokToggle(CurrentView(), selection) is not { } toggle) return;
            await _tikTok.ApplyAsync(toggle.SceneName, toggle.Changes);
            Announce(toggle.Description);
        }
        catch (Exception ex)
        {
            SetError(ArrangeToolsWords.CouldntChangeTikTok, ex);
        }
        finally
        {
            _changes.Release();
            if (!_disposed) ReadState();
        }
    }

    // ---- Crop sliders ----

    private int? CropItemId
    {
        get { lock (_lock) return _crop?.ItemId; }
    }

    private static bool CropMatches(CropSession? crop, ArrangeParameters p, int itemId) =>
        crop is not null && crop.ItemId == itemId && crop.SceneName == p.SceneName && crop.Picture == p.Picture;

    /// <summary>Crop in pixels for one side (left, top, right, bottom): this go's value while a crop is going on.</summary>
    public int CropPixels(ObsSceneItem item, int index)
    {
        var t = item.Transform;
        lock (_lock)
        {
            if (CropMatches(_crop, _parameters, item.Id)) return _crop!.Pixels[index];
        }

        return index switch { 0 => t.CropLeft, 1 => t.CropTop, 2 => t.CropRight, _ => t.CropBottom };
    }

    public int CropPercent(ObsSceneItem item, int index)
    {
        var t = item.Transform;
        return ObsLayoutMath.CropToPercent(CropPixels(item, index), index is 0 or 2 ? t.SourceWidth : t.SourceHeight);
    }

    public void OnCropInput(int id, int index, int percent) => SetCropPixels(id, index, percent, null);

    public async Task OnCropPixelsAsync(int id, int index, int pixels)
    {
        SetCropPixels(id, index, 0, Math.Max(0, pixels));
        await OnCropDoneAsync();
    }

    private void SetCropPixels(int id, int index, int percent, int? exactPixels)
    {
        var p = Parameters;
        if (p.SceneName is not { } sceneName) return;
        var item = CurrentScene()?.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || item.Locked) return;
        bool other;
        lock (_lock) other = _crop is not null && !CropMatches(_crop, p, id);
        if (other) FinishCrop();

        var following = p.IsTikTok && CurrentView()?.Follows(id) == true;
        CropChange change;
        lock (_lock)
        {
            var crop = _crop ??= new CropSession(sceneName, p.Picture, item, following);
            var start = crop.Start;
            crop.Pixels[index] = exactPixels ?? ObsLayoutMath.PercentToCrop(percent, index is 0 or 2 ? start.SourceWidth : start.SourceHeight);
            crop.Version++;
            crop.Last = ObsLayoutMath.WithCrop(start, crop.Pixels[0], crop.Pixels[1], crop.Pixels[2], crop.Pixels[3]);
            change = new CropChange(sceneName, crop.Picture, id, crop.Last);
        }

        _cropSender.Post(change);
    }

    public async Task OnCropDoneAsync()
    {
        CropSession? crop;
        int version;
        lock (_lock)
        {
            crop = _crop;
            if (crop is null) return;
            version = crop.Version;
        }

        RecordCrop(crop);
        await _cropSender.FlushAsync();

        // Keep showing this go's values until the crop has landed, so the slider never jumps back for a moment.
        var done = false;
        lock (_lock)
        {
            if (ReferenceEquals(_crop, crop) && crop.Version == version)
            {
                _crop = null;
                done = true;
            }
        }

        if (done && !_disposed) ReadState();
    }

    private void RecordCrop(CropSession crop)
    {
        lock (_lock)
        {
            if (crop.Version == crop.RecordedVersion) return;
        }

        var description = HistoryWords.CropSource(crop.RecordedFrom.SourceName);
        var following = crop.Following ? new HashSet<int> { crop.ItemId } : null;
        _history.Record(
            LayoutStep.Moved(crop.SceneName, description, [crop.RecordedFrom], [new ObsItemTransform(crop.ItemId, crop.Last)], following) with { Picture = crop.Picture },
            $"crop:{crop.Picture}:{crop.SceneName}:{crop.ItemId}");
        lock (_lock)
        {
            crop.RecordedFrom = crop.RecordedFrom with { Transform = crop.Last };
            crop.RecordedVersion = crop.Version;
            crop.Following = false;
        }
    }

    /// <summary>Records what the sliders did so far and lets the next change start from the real picture.</summary>
    private void FinishCrop()
    {
        CropSession? crop;
        lock (_lock)
        {
            crop = _crop;
            _crop = null;
        }

        if (crop is not null) RecordCrop(crop);
    }

    // ---- My layouts ----

    public Task UseLayoutAsync(SavedLayout layout) =>
        ChangeAsync(
            (scene, context, selection) => ArrangePresenter.PlanSavedLayout(layout, scene, selection, context),
            ArrangeToolsWords.CouldntUseLayout,
            ArrangeToolsWords.LayoutNothingChanged);

    /// <summary>What she picked in a saved layout's menu: "use:id", "rename:id" or "delete:id".</summary>
    public Task PickSavedAsync(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) return Task.CompletedTask;
        var id = key[(colon + 1)..];
        if (_library.Layouts.FirstOrDefault(l => l.Id == id) is not { } layout) return Task.CompletedTask;
        switch (key[..colon])
        {
            case "use":
                return UseLayoutAsync(layout);
            case "rename":
                OpenRename(layout);
                break;
            case "delete":
                DeleteLayout(layout);
                break;
        }

        return Task.CompletedTask;
    }

    private void DeleteLayout(SavedLayout layout)
    {
        ClearFeedback();
        try
        {
            if (!_libraryChanges.Delete(layout)) return;
        }
        catch (Exception ex)
        {
            SetError(ArrangeToolsWords.CouldntDelete, ex);
            return;
        }

        RequestFocus(); // Its button goes away; keep the keyboard in the panel.
    }

    public void OpenSave()
    {
        var scene = _obs.State.FindScene(Parameters.SceneName);
        if (scene is null) return;
        ClearFeedback();
        var picked = ArrangePresenter.Picked(scene, Current);
        _saveScene = scene.Name;
        _saveIds = picked.Select(i => i.Id).ToHashSet();
        var initial = UniqueName(picked.Count == 1 ? ArrangeToolsWords.SpotName(picked[0].SourceName) : ArrangeToolsWords.LayoutName(scene.Name));
        var intro = ArrangeToolsWords.NamingIntro(picked.Count, scene.Name, picked.Count > 0 ? picked[0].SourceName : null);
        Apply(s => s with { Renaming = null, NamingIntro = intro, NamingInitial = initial, Naming = true });
    }

    private void OpenRename(SavedLayout layout)
    {
        ClearFeedback();
        Apply(s => s with { Renaming = layout, NamingIntro = null, NamingInitial = layout.Name, Naming = true });
    }

    public void CloseNaming() => Apply(s => s with { Naming = false, Renaming = null });

    /// <summary>A name she doesn't have yet, so saving never replaces a layout by surprise.</summary>
    private string UniqueName(string name)
    {
        var start = SavedLayoutMath.CleanName(name);
        if (start.Length > SavedLayoutMath.MaxNameLength - 4) start = start[..(SavedLayoutMath.MaxNameLength - 4)].TrimEnd();
        if (!_library.NameExists(start)) return start;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{start} {n}";
            if (!_library.NameExists(candidate)) return candidate;
        }

        return start;
    }

    public string? ValidateName(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return ArrangeToolsWords.GiveItAName;
        if (trimmed.Length > SavedLayoutMath.MaxNameLength) return ArrangeToolsWords.NameTooLong;
        var clean = SavedLayoutMath.CleanName(trimmed);
        if (State.Renaming is { } layout)
        {
            return _library.Layouts.Any(l => l.Id != layout.Id && string.Equals(l.Name, clean, StringComparison.OrdinalIgnoreCase))
                ? ArrangeToolsWords.NameTaken
                : null;
        }

        return _library.IsFull && !_library.NameExists(clean) ? ArrangeToolsWords.LayoutsFull(_library.Layouts.Count) : null;
    }

    public string? NameNote(string name)
    {
        if (State.Renaming is not null || name.Length == 0) return null;
        var clean = SavedLayoutMath.CleanName(name);
        return _library.Layouts.FirstOrDefault(l => string.Equals(l.Name, clean, StringComparison.OrdinalIgnoreCase)) is { } existing
            ? ArrangeToolsWords.Replaces(existing.Name)
            : null;
    }

    /// <summary>Saves or renames, by what the dialog was opened for. Returns what to tell her when it didn't work, else null.</summary>
    public Task<string?> SubmitNameAsync(string name) => Task.FromResult(State.Renaming is { } layout ? RenameLayout(layout, name) : SaveLayout(name));

    private string? SaveLayout(string name)
    {
        var state = _obs.State;
        if (state.FindScene(_saveScene) is not { } scene) return ArrangeToolsWords.SceneGone;
        IReadOnlyList<ObsSceneItem> items = _saveIds.Count == 0 ? scene.Items : scene.Items.Where(i => _saveIds.Contains(i.Id)).ToList();
        var context = ArrangePresenter.ContextFor(state, scene);
        if (SavedLayoutMath.Capture(name, items, context.CanvasWidth, context.CanvasHeight, _time.GetLocalNow()) is not { } layout)
        {
            return ArrangeToolsWords.NothingToSave;
        }

        SavedLayout? saved;
        try
        {
            saved = _libraryChanges.Save(layout);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A layout could not be saved.");
            return ArrangeToolsWords.Failed(ArrangeToolsWords.CouldntSave, Describe(ex));
        }

        if (saved is null) return ArrangeToolsWords.LayoutsFull(_library.Layouts.Count);
        Show(ArrangeToolsWords.Saved(saved.Name));
        return null;
    }

    private string? RenameLayout(SavedLayout layout, string name)
    {
        if (_library.Layouts.All(l => l.Id != layout.Id)) return ArrangeToolsWords.LayoutGone;
        try
        {
            if (!_libraryChanges.Rename(layout, name)) return ArrangeToolsWords.NameTaken;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A layout could not be renamed.");
            return ArrangeToolsWords.Failed(ArrangeToolsWords.CouldntRename, Describe(ex));
        }

        Announce(ArrangeToolsWords.Renamed(SavedLayoutMath.CleanName(name)));
        return null;
    }

    // ---- State ----

    private void Apply(Func<ArrangeToolsState, ArrangeToolsState> change, bool notify = true)
    {
        var changed = false;
        lock (_lock)
        {
            var next = change(_state);
            if (!Equals(next, _state))
            {
                _state = next;
                changed = true;
            }
        }

        if (changed && notify) RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (!_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _obs.StateChanged -= OnStudioChanged;
        _tikTok.Changed -= OnStudioChanged;
        _history.Changed -= OnHistoryChanged;
        _globalHistory.Changed -= OnHistoryChanged;
        _library.Changed -= OnLibraryChanged;
        FinishCrop(); // Keep a crop that's still going undoable.
        _pendingFlush.Dispose();
    }

    private sealed record CropChange(string SceneName, LayoutPicture Picture, int ItemId, ObsTransform Transform);

    /// <summary>
    /// One go with the crop sliders on one thing. Crops are worked out from where it started so the picture never drifts,
    /// and each change is recorded for Undo (quick changes in a row become one step). In TikTok's picture,
    /// <see cref="Following"/> is true until the first step is recorded when it had no place of its own there yet.
    /// </summary>
    private sealed class CropSession(string sceneName, LayoutPicture picture, ObsSceneItem start, bool following)
    {
        public string SceneName { get; } = sceneName;
        public LayoutPicture Picture { get; } = picture;
        public int ItemId { get; } = start.Id;
        public ObsTransform Start { get; } = start.Transform;
        public ObsSceneItem RecordedFrom { get; set; } = start;
        public bool Following { get; set; } = following;
        public int[] Pixels { get; } = [start.Transform.CropLeft, start.Transform.CropTop, start.Transform.CropRight, start.Transform.CropBottom];
        public ObsTransform Last { get; set; } = start.Transform;
        public int Version { get; set; }
        public int RecordedVersion { get; set; }
    }
}
