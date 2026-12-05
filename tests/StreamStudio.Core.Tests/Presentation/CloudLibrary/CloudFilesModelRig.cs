using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Presentation.CloudLibrary;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Tests.Platforms;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>Who is listening to a fake's Changed event, so a test can prove the model let go of it.</summary>
internal sealed class Subscribers
{
    private readonly Lock _gate = new();
    private EventHandler? _handlers;

    public int Count
    {
        get
        {
            lock (_gate) return _handlers?.GetInvocationList().Length ?? 0;
        }
    }

    public void Add(EventHandler? handler)
    {
        lock (_gate) _handlers += handler;
    }

    public void Remove(EventHandler? handler)
    {
        lock (_gate) _handlers -= handler;
    }

    public void Raise(object sender)
    {
        EventHandler? handlers;
        lock (_gate) handlers = _handlers;
        handlers?.Invoke(sender, EventArgs.Empty);
    }
}

/// <summary>The library's list, answered the way a test says: a list, a failure, or not yet (held until the test lets it go).</summary>
internal sealed class FakeLister(WatchedTime time) : ICloudLibraryLister
{
    private readonly Lock _gate = new();
    private readonly List<int> _times = [];
    private readonly List<CancellationToken> _tokens = [];
    private Func<CancellationToken, Task<CloudLibraryListing>> _answer = _ => Task.FromResult(Listing());

    /// <summary>How many looks the library has had.</summary>
    public int Calls
    {
        get
        {
            lock (_gate) return _times.Count;
        }
    }

    /// <summary>When each look was made, in seconds since the clock started.</summary>
    public int[] Times
    {
        get
        {
            lock (_gate) return [.. _times];
        }
    }

    public CancellationToken[] Tokens
    {
        get
        {
            lock (_gate) return [.. _tokens];
        }
    }

    public static CloudLibraryListing Listing(params CloudAsset[] assets) => new()
    {
        Assets = assets,
        UsedBytes = assets.Sum(static asset => asset.Bytes),
        LimitBytes = 1L << 40,
    };

    public Task<CloudLibraryListing> ListQuietlyAsync(CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task<CloudLibraryListing>> answer;
        lock (_gate)
        {
            _times.Add(time.Seconds);
            _tokens.Add(cancellationToken);
            answer = _answer;
        }

        return answer(cancellationToken);
    }

    /// <summary>From now on, every look is answered with these files.</summary>
    public void Returns(params CloudAsset[] assets)
    {
        var listing = Listing(assets);
        lock (_gate) _answer = _ => Task.FromResult(listing);
    }

    /// <summary>From now on, every look fails like this.</summary>
    public void Fails(Exception problem)
    {
        lock (_gate) _answer = _ => Task.FromException<CloudLibraryListing>(problem);
    }

    /// <summary>From now on, a look waits until the test answers it. It still ends when the model stops it.</summary>
    public TaskCompletionSource<CloudLibraryListing> Hold()
    {
        var held = new TaskCompletionSource<CloudLibraryListing>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _answer = token => held.Task.WaitAsync(token);
        return held;
    }
}

/// <summary>Which library this PC is set up for. A test changes it the way saving or clearing the setup would.</summary>
internal sealed class FakeAccounts : ICloudAccountStore
{
    private readonly Subscribers _subscribers = new();
    private readonly Lock _gate = new();
    private CloudAccount _current;

    public FakeAccounts(bool setUp) => _current = Account(setUp);

    public CloudAccount Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    public int Listeners => _subscribers.Count;

    public event EventHandler? Changed
    {
        add => _subscribers.Add(value);
        remove => _subscribers.Remove(value);
    }

    /// <summary>A different library from the one a rig starts with.</summary>
    public static CloudAccount OtherLibrary => Account(true, "https://other.example/");

    public static CloudAccount Account(bool setUp, string address = "https://library.example/") => setUp
        ? new CloudAccount
        {
            TenantId = "11111111-2222-3333-4444-555555555555",
            ClientId = "66666666-7777-8888-9999-000000000000",
            ServiceAddress = address,
        }
        : new CloudAccount();

    public void Use(CloudAccount account)
    {
        lock (_gate) _current = account;
        _subscribers.Raise(this);
    }

    public void SetUp(bool setUp) => Use(Account(setUp));

    public string? Save(CloudAccount account)
    {
        Use(account);
        return null;
    }

    public void Clear() => Use(new CloudAccount());
}

/// <summary>The Microsoft sign-in: it does whatever the test says, and the test can say it changed.</summary>
internal sealed class FakeSignIn : ICloudSignIn
{
    private readonly Subscribers _subscribers = new();
    private readonly Lock _gate = new();
    private readonly List<CancellationToken> _tokens = [];
    private Func<CancellationToken, Task> _behaviour = static _ => Task.CompletedTask;

    public string? SignedInAs { get; set; }

    public int Calls
    {
        get
        {
            lock (_gate) return _tokens.Count;
        }
    }

    public CancellationToken[] Tokens
    {
        get
        {
            lock (_gate) return [.. _tokens];
        }
    }

    public Func<CancellationToken, Task> Behaviour
    {
        set
        {
            lock (_gate) _behaviour = value;
        }
    }

    public int Listeners => _subscribers.Count;

    public event EventHandler? Changed
    {
        add => _subscribers.Add(value);
        remove => _subscribers.Remove(value);
    }

    public void Raise() => _subscribers.Raise(this);

    public Task SignInAsync(CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task> behaviour;
        lock (_gate)
        {
            _tokens.Add(cancellationToken);
            behaviour = _behaviour;
        }

        return behaviour(cancellationToken);
    }
}

/// <summary>What is running (a stream or a recording), with a count of who is listening.</summary>
internal sealed class CountedActivity : IStudioActivity
{
    private readonly Subscribers _subscribers = new();
    private int _busy;

    public StudioBusy Busy => (StudioBusy)Volatile.Read(ref _busy);

    public int Listeners => _subscribers.Count;

    public event EventHandler? Changed
    {
        add => _subscribers.Add(value);
        remove => _subscribers.Remove(value);
    }

    public void Set(StudioBusy busy)
    {
        Volatile.Write(ref _busy, (int)busy);
        _subscribers.Raise(this);
    }
}

internal enum SyncAction
{
    Resync,
    Clear,
    ClearAndResync,
}

/// <summary>One request to the sync: which one, the videos it was told to remove, whether it was told library-only videos may go, and the token it was given.</summary>
internal sealed record SyncCall(SyncAction Action, IReadOnlyCollection<CloudAsset>? Assets, bool IncludesOnlyInLibrary, CancellationToken Token);

/// <summary>The send and bring-back. It records what it is asked and answers as the test says (true unless told otherwise).</summary>
internal sealed class FakeSync(CountedActivity activity) : ICloudLibrarySync
{
    private readonly Subscribers _subscribers = new();
    private readonly Lock _gate = new();
    private readonly List<SyncCall> _calls = [];
    private CloudSyncStatus _status = CloudSyncStatus.Idle;
    private IReadOnlySet<string> _onThisPc = new HashSet<string>();
    private Func<SyncCall, Task<bool>> _behaviour = static _ => Task.FromResult(true);
    private int _stops;

    public CloudSyncStatus Status
    {
        get
        {
            lock (_gate) return _status;
        }
    }

    /// <summary>Worked out from what is running each time it is asked, as the real one does.</summary>
    public string? WaitingFor => activity.Busy switch
    {
        StudioBusy.Streaming => "Your stream is live.",
        StudioBusy.Recording => "A recording is running.",
        _ => null,
    };

    public int CallCount
    {
        get
        {
            lock (_gate) return _calls.Count;
        }
    }

    public SyncCall[] Calls
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    public int Stops => Volatile.Read(ref _stops);

    public int Listeners => _subscribers.Count;

    public Func<SyncCall, Task<bool>> Behaviour
    {
        set
        {
            lock (_gate) _behaviour = value;
        }
    }

    public event EventHandler? Changed
    {
        add => _subscribers.Add(value);
        remove => _subscribers.Remove(value);
    }

    /// <summary>The sync now says this, and says it changed.</summary>
    public void Show(CloudSyncStatus status)
    {
        lock (_gate) _status = status;
        _subscribers.Raise(this);
    }

    public void HaveOnThisPc(params string[] assetIds)
    {
        var ids = assetIds.ToHashSet(StringComparer.Ordinal);
        lock (_gate) _onThisPc = ids;
    }

    public IReadOnlySet<string> AssetsOnThisPc()
    {
        lock (_gate) return _onThisPc;
    }

    public Task<bool> ResyncVideosAsync(CancellationToken cancellationToken) => Record(SyncAction.Resync, null, false, cancellationToken);

    public Task<bool> ClearVideosAsync(IReadOnlyCollection<CloudAsset> assets, bool includeOnlyInLibrary, CancellationToken cancellationToken) =>
        Record(SyncAction.Clear, assets, includeOnlyInLibrary, cancellationToken);

    public Task<bool> ClearAndResyncVideosAsync(IReadOnlyCollection<CloudAsset> assets, bool includeOnlyInLibrary, CancellationToken cancellationToken) =>
        Record(SyncAction.ClearAndResync, assets, includeOnlyInLibrary, cancellationToken);

    public void Stop() => Interlocked.Increment(ref _stops);

    private Task<bool> Record(SyncAction action, IReadOnlyCollection<CloudAsset>? assets, bool includeOnlyInLibrary, CancellationToken token)
    {
        var call = new SyncCall(action, assets, includeOnlyInLibrary, token);
        Func<SyncCall, Task<bool>> behaviour;
        lock (_gate)
        {
            _calls.Add(call);
            behaviour = _behaviour;
        }

        return behaviour(call);
    }
}

/// <summary>
/// A Cloud files page model wired to fakes and a clock that only a test moves. The model's loop runs on the thread pool, so a test
/// waits for it to settle (<see cref="ExpectDueAsync"/>) before it looks at what it did or moves the clock.
/// </summary>
internal sealed class CloudFilesRig : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<CloudFilesState> _seen = [];

    /// <param name="setUp">Whether the library is set up on this PC.</param>
    /// <param name="sync">What the sync already says when the page opens.</param>
    /// <param name="busy">What is already running when the page opens.</param>
    public CloudFilesRig(bool setUp = true, CloudSyncStatus? sync = null, StudioBusy busy = StudioBusy.Nothing)
    {
        Lister = new FakeLister(Time);
        Accounts = new FakeAccounts(setUp);
        SignIn = new FakeSignIn();
        Activity = new CountedActivity();
        Sync = new FakeSync(Activity);
        if (sync is not null) Sync.Show(sync);
        if (busy != StudioBusy.Nothing) Activity.Set(busy);
        Model = new CloudFilesModel(Lister, Accounts, SignIn, Sync, Activity, Time, new Recorder<CloudFilesModel>(Log));
        Model.Changed += (_, _) =>
        {
            var state = Model.State;
            lock (_gate) _seen.Add(state);
        };
    }

    /// <summary>A started model whose first look showed these files and is now waiting for the next one.</summary>
    public static async Task<CloudFilesRig> ReadyAsync(params CloudAsset[] assets)
    {
        var rig = new CloudFilesRig();
        try
        {
            rig.Lister.Returns(assets);
            rig.Start();
            await rig.ExpectDueAsync(15);
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    /// <summary>A started model whose first look found nobody signed in and is now waiting a minute.</summary>
    public static async Task<CloudFilesRig> SignedOutAsync()
    {
        var rig = new CloudFilesRig();
        try
        {
            rig.Lister.Fails(new CloudLibraryException(CloudProblemKind.SignInRequired, "Sign in first."));
            rig.Start();
            await rig.ExpectDueAsync(60);
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    public WatchedTime Time { get; } = new();

    public SharedLog Log { get; } = new();

    public FakeLister Lister { get; }

    public FakeAccounts Accounts { get; }

    public FakeSignIn SignIn { get; }

    public CountedActivity Activity { get; }

    public FakeSync Sync { get; }

    public CloudFilesModel Model { get; }

    public CloudFilesState State => Model.State;

    /// <summary>The state as it was each time the model said it changed.</summary>
    public CloudFilesState[] Seen
    {
        get
        {
            lock (_gate) return [.. _seen];
        }
    }

    public int Changes
    {
        get
        {
            lock (_gate) return _seen.Count;
        }
    }

    /// <summary>The files in the list, in the order the page draws them.</summary>
    public string[] Ids => [.. State.Rows.Select(static row => row.AssetId)];

    public void Start() => Model.Start();

    public Task UntilAsync(Func<CloudFilesState, bool> condition, string because) =>
        Checks.UntilAsync(() => condition(Model.State), because, detail: Describe);

    /// <summary>Waits until the model is waiting for exactly these moments (seconds since the clock started).</summary>
    public Task ExpectDueAsync(params int[] due) =>
        Checks.UntilAsync(() => Time.DueTimes.SequenceEqual(due.Order()), $"the model to be waiting until {string.Join(", ", due)} s", detail: Describe);

    /// <summary>Waits until the library has been looked at at exactly these moments.</summary>
    public Task LooksAsync(params int[] seconds) =>
        Checks.UntilAsync(() => Lister.Times.SequenceEqual(seconds), $"the library to have been looked at at {string.Join(", ", seconds)} s", detail: Describe);

    /// <summary>Waits for the model to be waiting for this moment and nothing else, then moves the clock there.</summary>
    public async Task AdvanceToAsync(int seconds)
    {
        await ExpectDueAsync(seconds);
        Time.AdvanceTo(seconds);
    }

    public string Describe() =>
        $"Looks at [{string.Join(", ", Lister.Times)}] s; waiting until [{string.Join(", ", Time.DueTimes)}] s; clock at {Time.Seconds} s; {State.Phase}; problem: {State.Problem ?? "none"}.";

    public void Dispose() => Model.Dispose();
}
