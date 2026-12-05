using System.Globalization;
using Microsoft.Extensions.Logging;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Presentation.CloudLibrary;

/// <summary>What the Cloud files page has to show: it can't look yet, it is still looking, or it has a list.</summary>
public enum CloudFilesPhase
{
    /// <summary>The cloud library hasn't been set up on this PC.</summary>
    NotSetUp,

    /// <summary>It is set up, but nobody is signed in. Looking never opens a sign-in by itself.</summary>
    SignedOut,

    /// <summary>The first look is on its way.</summary>
    Loading,

    /// <summary>There is a list. It is out of date when <see cref="CloudFilesState.Problem"/> says the last look failed.</summary>
    Ready,

    /// <summary>The first look failed, so there is no list to show yet.</summary>
    Unavailable,
}

/// <summary>Everything the Cloud files page draws that changes. <see cref="Rows"/> keeps the same list instance until the library's files change, so an unchanged look draws nothing.</summary>
/// <param name="Rows">Every file the library holds, newest first. The page picks the folder, search and order from these.</param>
/// <param name="UpdatedAt">When the list was last looked at, to the minute. Null until the first look works.</param>
/// <param name="Problem">Why the last look failed, or null.</param>
/// <param name="Refreshing">She asked for a fresh look and it isn't done.</param>
/// <param name="Working">This page started a clean-up or a resync that is still running.</param>
/// <param name="Sync">What the send and bring-back is doing, without a message left over from before the page opened.</param>
/// <param name="WaitingFor">What is running that holds sending, or null.</param>
/// <param name="Notice">A line to show above the list until she dismisses it, or null.</param>
public sealed record CloudFilesState(
    CloudFilesPhase Phase,
    IReadOnlyList<CloudFileRow> Rows,
    CloudFolder Folder,
    string Search,
    CloudSort Sort,
    long UsedBytes,
    long LimitBytes,
    DateTimeOffset? UpdatedAt,
    string? Problem,
    bool Refreshing,
    bool SigningIn,
    bool Working,
    CloudSyncStatus Sync,
    string? WaitingFor,
    string? Notice)
{
    public static CloudFilesState Start(bool setUp, CloudSyncStatus sync, string? waitingFor) => new(
        setUp ? CloudFilesPhase.Loading : CloudFilesPhase.NotSetUp,
        [],
        CloudFolder.All,
        "",
        CloudSort.Newest,
        0,
        0,
        null,
        null,
        false,
        false,
        false,
        sync,
        waitingFor,
        null);
}

/// <summary>
/// What the Cloud files page shows and does. While the page is open the model looks at the library by itself, and always quietly:
/// it never opens a sign-in. It looks again soon after something changes (a file sent, a video removed, a sign-in) and otherwise on a
/// timer that is shorter while files are being sent, and longer while a stream or recording is running or nothing can be seen yet.
/// Looking only reads the library's list. It never downloads or changes a file.
/// </summary>
public sealed class CloudFilesModel : PageModel<CloudFilesState>, IDisposable
{
    private static readonly TimeSpan Resting = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Watching = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WhileLive = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WhileNotReady = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    // However many things change at once, the library is looked at no more often than this.
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(2);

    // A file the library still lists as being sent after this long was probably given up on, so it doesn't keep the quick timer going.
    private static readonly TimeSpan StillSending = TimeSpan.FromHours(6);

    private readonly ICloudLibraryLister _lister;
    private readonly ICloudAccountStore _account;
    private readonly ICloudSignIn _signIn;
    private readonly ICloudLibrarySync _sync;
    private readonly IStudioActivity _activity;
    private readonly TimeProvider _time;
    private readonly ILogger<CloudFilesModel> _logger;
    private readonly CancellationTokenSource _stop = new();

    // Guarded by Gate.
    private Task? _loop;
    private Wake _wake;
    private TaskCompletionSource? _signal;
    private int _epoch;
    private CloudSyncStatus _lastSync = CloudSyncStatus.Idle;
    private string? _staleMessage;

    // Only the loop reads and writes these.
    private int _failures;
    private DateTimeOffset _lastLooked = DateTimeOffset.MinValue;

    public CloudFilesModel(
        ICloudLibraryLister lister,
        ICloudAccountStore account,
        ICloudSignIn signIn,
        ICloudLibrarySync sync,
        IStudioActivity activity,
        TimeProvider time,
        ILogger<CloudFilesModel> logger)
        : base(Initial(account))
    {
        ArgumentNullException.ThrowIfNull(lister);
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _lister = lister;
        _account = account;
        _signIn = signIn;
        _sync = sync;
        _activity = activity;
        _time = time;
        _logger = logger;

        // Subscribed first and read after, so a change that lands in between isn't missed.
        account.Changed += OnAccountChanged;
        signIn.Changed += OnSignInChanged;
        sync.Changed += OnSyncChanged;
        activity.Changed += OnActivityChanged;
        var status = sync.Status;
        var waiting = sync.WaitingFor;
        lock (Gate)
        {
            // What the sync said before this page opened is old news, so it isn't shown as if it just happened.
            _staleMessage = status.Message;
            _lastSync = status;
        }

        UpdateQuietly(s => s with { Sync = status with { Message = null }, WaitingFor = waiting });
    }

    private enum Wake
    {
        /// <summary>The timer ran out.</summary>
        Timer,

        /// <summary>Something changed, so look again, but not sooner than <see cref="MinGap"/> after the last look.</summary>
        Soon,

        /// <summary>She asked, so look at once.</summary>
        Now,
    }

    /// <summary>Starts keeping the list up to date. Does nothing the second time, or after the page has gone.</summary>
    public void Start()
    {
        lock (Gate)
        {
            if (_loop is not null || IsClosed) return;
            var stop = _stop.Token;
            _loop = Task.Run(() => LoopAsync(stop), CancellationToken.None);
        }
    }

    /// <summary>Looks again now, instead of waiting for the timer.</summary>
    public void RefreshNow()
    {
        UpdateWhileOpen(s => s.Phase == CloudFilesPhase.NotSetUp ? s : s with { Refreshing = true });
        LookAgain(urgent: true);
    }

    /// <summary>Opens the Microsoft sign-in, for when the library is set up but nobody is signed in.</summary>
    public async Task SignInAsync()
    {
        var began = false;
        UpdateWhileOpen(s =>
        {
            if (s.SigningIn || s.Phase != CloudFilesPhase.SignedOut) return s;
            began = true;
            return s with { SigningIn = true, Notice = null };
        });
        if (!began) return;

        try
        {
            await _signIn.SignInAsync(StopToken()).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The page went, or the sign-in window was closed.
        }
        catch (CloudLibraryException ex)
        {
            UpdateWhileOpen(s => s with { Notice = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The cloud library sign-in didn't finish: {Problem}", ex.GetType().Name);
            UpdateWhileOpen(s => s with { Notice = CloudFilesWords.SignInDidNotFinish });
        }
        finally
        {
            UpdateWhileOpen(s => s with { SigningIn = false });
            LookAgain(urgent: true);
        }
    }

    public void SelectFolder(CloudFolder folder) => UpdateWhileOpen(s => s with { Folder = folder });

    public void SetSearch(string? text) => UpdateWhileOpen(s => s with { Search = text ?? "" });

    public void SetSort(CloudSort sort) => UpdateWhileOpen(s => s with { Sort = sort });

    public void DismissNotice() => UpdateWhileOpen(s => s with { Notice = null });

    /// <summary>Stops what is being sent, brought back or removed, whichever page started it.</summary>
    public void StopWork() => _sync.Stop();

    /// <summary>Sends the recordings and clips on this PC that the library is missing. It runs on if she leaves the page.</summary>
    public async Task ResyncAsync()
    {
        if (!BeginWork()) return;
        await RunWorkAsync(token => _sync.ResyncVideosAsync(token)).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the videos in <paramref name="plan"/> from the library, then sends the recordings and clips on this PC again when
    /// <paramref name="resync"/> is set. The plan is what the page showed her, so nothing is removed that she wasn't told about.
    /// The page's list can be a few seconds old, so the sync looks at each finished video again right before it goes: one that is no
    /// longer on this PC stays unless she chose to remove library-only videos. Files on this PC are never touched. It runs on if she
    /// leaves the page.
    /// </summary>
    public async Task ClearAsync(CloudClearPlan plan, bool resync)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Count == 0)
        {
            UpdateWhileOpen(s => s with { Notice = CloudFilesWords.NothingToRemove });
            return;
        }

        if (!BeginWork()) return;
        await RunWorkAsync(token => resync
            ? _sync.ClearAndResyncVideosAsync(plan.Assets, plan.IncludesOnlyInLibrary, token)
            : _sync.ClearVideosAsync(plan.Assets, plan.IncludesOnlyInLibrary, token)).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Task? loop;
        lock (Gate)
        {
            if (!Close()) return;
            loop = _loop;
        }

        _account.Changed -= OnAccountChanged;
        _signIn.Changed -= OnSignInChanged;
        _sync.Changed -= OnSyncChanged;
        _activity.Changed -= OnActivityChanged;
        _stop.Cancel();

        // The loop may still be using the token, so it is let go only once the loop has ended.
        if (loop is null) _stop.Dispose();
        else _ = loop.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), _stop, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>How long to wait before looking again.</summary>
    internal static TimeSpan NextDelay(CloudFilesState state, int failures, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Phase is CloudFilesPhase.NotSetUp or CloudFilesPhase.SignedOut) return WhileNotReady;
        if (failures > 0) return Backoff[Math.Min(failures, Backoff.Length) - 1];
        if (state.WaitingFor is not null) return WhileLive;
        if (state.Sync.Busy || state.Rows.Any(row => !row.Ready && now - row.Asset.CreatedAt < StillSending)) return Watching;
        return Resting;
    }

    private static CloudFilesState Initial(ICloudAccountStore account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return CloudFilesState.Start(account.Current.IsComplete, CloudSyncStatus.Idle, null);
    }

    private static CloudFilesState Cleared(CloudFilesState state, CloudFilesPhase phase) => state with
    {
        Phase = phase,
        Rows = [],
        UsedBytes = 0,
        LimitBytes = 0,
        UpdatedAt = null,
        Problem = null,
        Refreshing = false,
    };

    private static bool Differs(CloudSyncStatus before, CloudSyncStatus after) =>
        before.Busy != after.Busy
        || before.Current != after.Current
        || before.Sent != after.Sent
        || before.KeptHere != after.KeptHere
        || before.BroughtBack != after.BroughtBack
        || before.Preparing != after.Preparing
        || before.Message != after.Message;

    private async Task LoopAsync(CancellationToken stop)
    {
        try
        {
            var wake = Wake.Now;
            while (true)
            {
                if (wake == Wake.Soon) await HoldOffAsync(stop).ConfigureAwait(false);
                await LookAsync(stop).ConfigureAwait(false);
                wake = await WaitAsync(stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The page went.
        }
        catch (Exception ex)
        {
            _logger.LogError("The Cloud files page stopped keeping itself up to date: {Problem}", ex.GetType().Name);
        }
    }

    // However many things changed, two looks are never closer together than MinGap.
    private async Task HoldOffAsync(CancellationToken stop)
    {
        var remaining = MinGap - (_time.GetUtcNow() - _lastLooked);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, _time, stop).ConfigureAwait(false);
    }

    private async Task LookAsync(CancellationToken stop)
    {
        int epoch;
        lock (Gate)
        {
            // Anything that asked before this point is answered by this look.
            _wake = Wake.Timer;
            epoch = _epoch;
        }

        // Also puts right a sync status that two changes on two threads left out of order.
        TakeSync();
        try
        {
            if (!_account.Current.IsComplete)
            {
                _failures = 0;
                UpdateWhileOpen(s => epoch != _epoch ? s : Cleared(s, CloudFilesPhase.NotSetUp));
                return;
            }

            var listing = await _lister.ListQuietlyAsync(stop).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            var rows = CloudFilesPresenter.Rows(listing.Assets, _sync.AssetsOnThisPc(), now, _time.LocalTimeZone, CultureInfo.CurrentCulture);
            var minute = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
            _failures = 0;
            UpdateWhileOpen(s => epoch != _epoch
                ? s
                : s with
                {
                    Phase = CloudFilesPhase.Ready,
                    Rows = rows.SequenceEqual(s.Rows) ? s.Rows : rows,
                    UsedBytes = listing.UsedBytes,
                    LimitBytes = listing.LimitBytes,
                    UpdatedAt = minute,
                    Problem = null,
                    Refreshing = false,
                });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw;
        }
        catch (CloudLibraryException ex) when (ex.Kind == CloudProblemKind.SignInRequired)
        {
            // Nobody is signed in, or the library was cleared from this PC. Either way the old list isn't shown any more.
            _failures = 0;
            var phase = _account.Current.IsComplete ? CloudFilesPhase.SignedOut : CloudFilesPhase.NotSetUp;
            UpdateWhileOpen(s => epoch != _epoch ? s : Cleared(s, phase));
        }
        catch (CloudLibraryException ex)
        {
            Failed(ex.Message, epoch);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Looking in the cloud library didn't work: {Problem}", ex.GetType().Name);
            Failed(CloudFilesWords.CouldNotReach, epoch);
        }
        finally
        {
            _lastLooked = _time.GetUtcNow();
        }
    }

    // The old list stays on screen with the reason, until a look works again.
    private void Failed(string problem, int epoch)
    {
        _failures = Math.Min(_failures + 1, Backoff.Length);
        UpdateWhileOpen(s => epoch != _epoch
            ? s
            : s with
            {
                Phase = s.UpdatedAt is null ? CloudFilesPhase.Unavailable : s.Phase,
                Problem = problem,
                Refreshing = false,
            });
    }

    private async Task<Wake> WaitAsync(CancellationToken stop)
    {
        TaskCompletionSource signal;
        TimeSpan delay;
        lock (Gate)
        {
            if (_wake != Wake.Timer)
            {
                var already = _wake;
                _wake = Wake.Timer;
                return already;
            }

            signal = _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            delay = NextDelay(State, _failures, _time.GetUtcNow());
        }

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var elapsed = Task.Delay(delay, _time, timer.Token);
        await Task.WhenAny(elapsed, signal.Task).ConfigureAwait(false);
        await timer.CancelAsync().ConfigureAwait(false);
        try
        {
            await elapsed.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped waiting early: either something changed, or the page went.
        }

        Wake wake;
        lock (Gate)
        {
            _signal = null;
            wake = _wake;
            _wake = Wake.Timer;
        }

        stop.ThrowIfCancellationRequested();
        return wake;
    }

    // Asks the loop to look again. Never downgrades a request that is already waiting to be served.
    private void LookAgain(bool urgent)
    {
        TaskCompletionSource? signal;
        lock (Gate)
        {
            if (IsClosed) return;
            var wanted = urgent ? Wake.Now : Wake.Soon;
            if (wanted > _wake) _wake = wanted;
            signal = _signal;
        }

        signal?.TrySetResult();
    }

    /// <summary>Copies what the sync is doing into the state. True when that changed in a way that can change the list, which is more than how far a file has got.</summary>
    private bool TakeSync()
    {
        var status = _sync.Status;
        var waiting = _sync.WaitingFor;
        CloudSyncStatus shown;
        bool meaningful;
        lock (Gate)
        {
            meaningful = Differs(_lastSync, status);
            _lastSync = status;
            if (_staleMessage is not null && status.Message == _staleMessage)
            {
                shown = status with { Message = null };
            }
            else
            {
                _staleMessage = null;
                shown = status;
            }
        }

        UpdateWhileOpen(s => s with { Sync = shown, WaitingFor = waiting });
        return meaningful;
    }

    private bool BeginWork()
    {
        var began = false;
        UpdateWhileOpen(s =>
        {
            if (s.Working || s.Phase != CloudFilesPhase.Ready) return s;
            began = true;
            return s with { Working = true, Notice = null };
        });
        return began;
    }

    private async Task RunWorkAsync(Func<CancellationToken, Task<bool>> work)
    {
        try
        {
            // It isn't tied to this page, so leaving the page doesn't stop it. Stop ends it from here or from the Cloud library page.
            if (!await work(CancellationToken.None).ConfigureAwait(false))
            {
                UpdateWhileOpen(s => s with { Notice = CloudFilesWords.SomethingIsRunning });
            }
        }
        catch (OperationCanceledException)
        {
            // It was stopped.
        }
        catch (CloudLibraryException ex)
        {
            UpdateWhileOpen(s => s with { Notice = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("A cloud library clean-up didn't finish: {Problem}", ex.GetType().Name);
            UpdateWhileOpen(s => s with { Notice = CloudFilesWords.DidNotWork });
        }
        finally
        {
            UpdateWhileOpen(s => s with { Working = false });
            LookAgain(urgent: true);
        }
    }

    private CancellationToken StopToken()
    {
        try
        {
            return IsClosed ? new CancellationToken(true) : _stop.Token;
        }
        catch (ObjectDisposedException)
        {
            return new CancellationToken(true);
        }
    }

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        var setUp = _account.Current.IsComplete;
        UpdateWhileOpen(s =>
        {
            // A look that is already on its way was for the old library, so its answer is dropped.
            _epoch++;
            return Cleared(s, setUp ? CloudFilesPhase.Loading : CloudFilesPhase.NotSetUp);
        });
        LookAgain(urgent: true);
    }

    private void OnSignInChanged(object? sender, EventArgs e) => LookAgain(urgent: false);

    private void OnSyncChanged(object? sender, EventArgs e)
    {
        if (TakeSync()) LookAgain(urgent: false);
    }

    private void OnActivityChanged(object? sender, EventArgs e)
    {
        var waiting = _sync.WaitingFor;
        UpdateWhileOpen(s => s with { WaitingFor = waiting });
    }
}
