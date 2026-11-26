using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.App.Shell;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// How a pop-out window's host catches its window up (the app's <c>ReconcilingWindowHost</c>, compiled in here): on
/// the window's own thread, always to the latest call, once for calls that came while that thread was busy, and quietly
/// unless the window went by itself. The window is a fake, on a thread of the test's own. These need nothing else, so
/// they always run.
/// </summary>
public sealed class ReconcilingWindowHostTests : IDisposable
{
    private readonly WindowThread _thread = new();

    public void Dispose() => _thread.Dispose();

    [Fact]
    public void Calls_made_while_its_thread_is_busy_are_caught_up_with_once_to_the_latest()
    {
        using var host = new TestHost(_thread.Dispatcher);

        using (_thread.Busy())
        {
            host.Apply(true);
            host.Apply(false);
            host.Apply(true);
        }

        _thread.WaitUntilIdle();
        var window = Assert.Single(host.Made);
        Assert.Equal((1, 0), (window.Opens, window.Closes));
        Assert.Equal(1, host.Passes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_call_on_the_windows_thread_catches_up_there_and_then_unless_the_host_always_waits(bool atOnce)
    {
        using var host = new TestHost(_thread.Dispatcher, atOnce);

        var openRightAway = _thread.Run(() =>
        {
            host.Apply(true);
            return host.Window is not null;
        });

        _thread.WaitUntilIdle();
        Assert.Equal(atOnce, openRightAway);
        Assert.NotNull(host.Window);
    }

    [Fact]
    public void A_call_while_the_window_opens_is_caught_up_with_before_it_finishes()
    {
        using var host = new TestHost(_thread.Dispatcher);
        host.Making = window => window.WhileOpening = () => host.Apply(false);

        _thread.Run(() => host.Apply(true));

        var window = Assert.Single(host.Made);
        Assert.Equal((1, 1), (window.Opens, window.Closes));
        Assert.Null(host.Window);
        Assert.Equal(0, host.Unexpected);
    }

    [Fact]
    public void A_window_that_fails_to_open_is_tidied_up_and_reported_once_the_opening_is_over()
    {
        using var host = new TestHost(_thread.Dispatcher);
        host.Making = window => window.FailsToOpen = true;

        var reportedMeanwhile = _thread.Run(() =>
        {
            host.Apply(true);
            return host.Unexpected;
        });

        _thread.WaitUntilIdle();
        var window = Assert.Single(host.Made);
        Assert.Equal(0, reportedMeanwhile);
        Assert.Equal(1, host.Unexpected);
        Assert.Equal(1, window.Closes);
        Assert.False(window.Listened);
        Assert.Equal(1, host.Releases);
        Assert.Null(host.Window);
    }

    [Fact]
    public void Closing_it_is_quiet_but_a_window_that_goes_by_itself_is_reported()
    {
        using var host = new TestHost(_thread.Dispatcher);
        var closeRequests = 0;
        host.CloseRequested += (_, _) => closeRequests++;

        _thread.Run(() => host.Apply(true));
        var first = host.Window!;
        _thread.Run(first.PressClose);
        _thread.Run(() => host.Apply(false));

        Assert.Equal(1, closeRequests);
        Assert.Equal(1, first.Closes);
        Assert.False(first.Listened);
        Assert.Equal(0, host.Unexpected);
        Assert.Equal(1, host.Releases);

        _thread.Run(() => host.Apply(true));
        var second = host.Window!;
        _thread.Run(second.WindowsClosedIt);

        Assert.Equal(1, host.Unexpected);
        Assert.Null(host.Window);
        Assert.False(second.Listened);
        Assert.Equal(0, second.Closes);
        Assert.Equal(2, host.Releases);
    }

    [Fact]
    public void Disposing_closes_the_window_and_later_calls_change_nothing()
    {
        var host = new TestHost(_thread.Dispatcher);
        _thread.Run(() => host.Apply(true));
        var window = host.Window!;

        host.Dispose();
        _thread.WaitUntilIdle();
        host.Apply(true);
        _thread.WaitUntilIdle();

        Assert.Single(host.Made);
        Assert.Equal(1, window.Closes);
        Assert.Null(host.Window);
        Assert.Equal(0, host.Unexpected);
    }

    [Fact]
    public void Without_a_window_thread_nothing_opens_and_disposing_only_lets_go()
    {
        var host = new TestHost(dispatcher: null);

        host.Apply(true);
        host.Dispose();

        Assert.Empty(host.Made);
        Assert.Equal(1, host.Releases);
    }

    /// <summary>A thread with a dispatcher, as a window's.</summary>
    private sealed class WindowThread : IDisposable
    {
        private readonly Thread _thread;

        public WindowThread()
        {
            using var ready = new ManualResetEventSlim();
            Dispatcher? dispatcher = null;
            _thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "Test window",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();
            Dispatcher = dispatcher!;
        }

        public Dispatcher Dispatcher { get; }

        public void Run(Action action) => Dispatcher.Invoke(action);

        public T Run<T>(Func<T> action) => Dispatcher.Invoke(action);

        /// <summary>Waits until everything queued on the thread has run.</summary>
        public void WaitUntilIdle() => Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        /// <summary>Keeps the thread busy until it's disposed, so calls meanwhile can only queue their work.</summary>
        public IDisposable Busy()
        {
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            _ = Dispatcher.InvokeAsync(() =>
            {
                started.Set();
                release.Wait();
            });
            started.Wait();
            return new Release(release);
        }

        public void Dispose()
        {
            Dispatcher.InvokeShutdown();
            _thread.Join();
        }

        private sealed class Release(ManualResetEventSlim release) : IDisposable
        {
            public void Dispose() => release.Set();
        }
    }

    private sealed class TestHost : ReconcilingWindowHost<FakeWindow, bool>
    {
        private readonly Dispatcher? _dispatcher;
        private readonly bool _atOnce;

        public TestHost(Dispatcher? dispatcher, bool atOnce = true)
            : base(NullLogger.Instance, "test window")
        {
            _dispatcher = dispatcher;
            _atOnce = atOnce;
            ClosedUnexpectedly += (_, _) => Unexpected++;
        }

        public List<FakeWindow> Made { get; } = [];

        /// <summary>Runs on each window as it's made.</summary>
        public Action<FakeWindow>? Making { get; set; }

        /// <summary>How many times the window's thread worked out what the window should be.</summary>
        public int Passes { get; private set; }

        public int Releases { get; private set; }

        public int Unexpected { get; private set; }

        protected override bool CatchesUpAtOnce => _atOnce;

        protected override bool IsOpen(bool state)
        {
            if (_dispatcher?.CheckAccess() == true) Passes++;
            return state;
        }

        protected override FakeWindow Create(bool state)
        {
            var window = new FakeWindow();
            Making?.Invoke(window);
            Made.Add(window);
            return window;
        }

        protected override void Release() => Releases++;

        protected override Dispatcher? WindowDispatcher(bool opening) => _dispatcher;
    }

    private sealed class FakeWindow : IHostedWindow
    {
        public event EventHandler? CloseClicked;

        public event EventHandler? Closed;

        public int Opens { get; private set; }

        public int Closes { get; private set; }

        public bool FailsToOpen { get; set; }

        /// <summary>Runs while it opens, as something happening on the window's thread meanwhile.</summary>
        public Action? WhileOpening { get; set; }

        public bool Listened => CloseClicked is not null || Closed is not null;

        public void Open()
        {
            Opens++;
            WhileOpening?.Invoke();
            if (FailsToOpen) throw new InvalidOperationException("Windows didn't show it.");
        }

        /// <summary>Like a WPF window, closing it raises <see cref="Closed"/>.</summary>
        public void Close()
        {
            Closes++;
            Closed?.Invoke(this, EventArgs.Empty);
        }

        public void PressClose() => CloseClicked?.Invoke(this, EventArgs.Empty);

        public void WindowsClosedIt() => Closed?.Invoke(this, EventArgs.Empty);
    }
}
