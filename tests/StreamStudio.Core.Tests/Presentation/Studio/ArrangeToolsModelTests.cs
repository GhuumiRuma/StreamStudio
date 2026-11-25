using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Layouts;
using StreamStudio.Core.Tests.Obs;
using static StreamStudio.Core.Tests.Obs.ObsStudioServiceLayoutTests;

namespace StreamStudio.Core.Tests.Presentation.Studio;

[Collection("ObsStudioService static timing")]
public sealed class ArrangeToolsModelTests : IDisposable
{
    private static readonly ArrangeExactField Left = new("x", "Left", false, b => b.X, (b, v) => b with { X = v });

    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-arrange-" + Guid.NewGuid().ToString("N"));

    public ArrangeToolsModelTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Typing_a_position_moves_the_thing_says_so_and_can_be_undone_from_the_model()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var rig = new Rig(studio, _time, _root);
        var camera = Find(studio, "Camera");
        rig.Model.SetParameters(rig.Pick(camera.Id));

        await rig.Model.SetExactAsync(camera.Id, Left, "120");

        Assert.Equal(120, Find(studio, "Camera").Transform.PositionX);
        Assert.NotNull(rig.Model.State.Undo);
        Assert.False(string.IsNullOrEmpty(rig.Model.State.Message));

        await rig.Model.UndoAsync();

        Assert.Equal(0, Find(studio, "Camera").Transform.PositionX);
        Assert.NotNull(rig.Model.State.Redo);
        await rig.Model.RedoAsync();
        Assert.Equal(120, Find(studio, "Camera").Transform.PositionX);
    }

    [Fact]
    public async Task Something_that_is_not_a_number_is_refused_and_saying_it_twice_still_changes_the_words()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var rig = new Rig(studio, _time, _root);
        var camera = Find(studio, "Camera");
        rig.Model.SetParameters(rig.Pick(camera.Id));

        await rig.Model.SetExactAsync(camera.Id, Left, "abc");
        var first = rig.Model.State.Message;
        await rig.Model.SetExactAsync(camera.Id, Left, "abc");

        Assert.Equal(ArrangeToolsWords.TypeANumber, first);
        Assert.Equal(first + "\u00A0", rig.Model.State.Message);
        Assert.Null(rig.Model.State.Undo);
    }

    [Fact]
    public async Task A_layout_name_must_be_given_short_enough_and_not_already_used()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var rig = new Rig(studio, _time, _root);
        var camera = Find(studio, "Camera");
        rig.Model.SetParameters(rig.Pick(camera.Id));

        Assert.Equal(ArrangeToolsWords.GiveItAName, rig.Model.ValidateName("   "));
        Assert.Equal(ArrangeToolsWords.NameTooLong, rig.Model.ValidateName(new string('a', 500)));
        Assert.Null(rig.Model.ValidateName("Chatting"));
    }

    [Fact]
    public async Task Changed_is_raised_for_a_change_and_not_after_dispose()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var rig = new Rig(studio, _time, _root);
        var camera = Find(studio, "Camera");
        rig.Model.SetParameters(rig.Pick(camera.Id));
        var raised = 0;
        rig.Model.Changed += (_, _) => Interlocked.Increment(ref raised);

        await rig.Model.SetExactAsync(camera.Id, Left, "abc");
        Assert.True(raised > 0);

        rig.Model.Dispose();
        var before = raised;
        await rig.Model.SetExactAsync(camera.Id, Left, "abc");
        Assert.Equal(before, raised);
    }

    [Fact]
    public async Task A_read_that_started_before_the_page_changed_cannot_overwrite_the_newer_one()
    {
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var tiktok = new GatedTikTok(new FakeTikTokLayout(studio));
        using var rig = new Rig(studio, _time, _root, tiktok);
        var camera = Find(studio, "Camera");
        await tiktok.EditAsync("Scene");
        var tall = new ArrangeParameters("Scene", LayoutPicture.TikTok, LayoutSelection.One(camera.Id), true, true, false, false);
        rig.Model.SetParameters(tall);
        Assert.NotNull(rig.Model.State.View);

        _time.Advance(TimeSpan.FromSeconds(1)); // The throttle has passed, so the read starts at once.
        tiktok.Arm();
        var stale = Task.Run(() => tiktok.Raise());
        // A refresh already waiting out its throttle must be let through, from a thread that isn't this one:
        // the read blocks until released, and this thread is the one that releases it.
        var testThread = Environment.CurrentManagedThreadId;
        var clock = Task.Factory.StartNew(() =>
        {
            for (var i = 0; i < 200 && !tiktok.Entered.Wait(50); i++) _time.Advance(TimeSpan.FromSeconds(1));
        }, TaskCreationOptions.LongRunning);
        await clock;

        Assert.True(tiktok.Entered.IsSet);
        Assert.NotEqual(testThread, tiktok.EnteredOnThread);
        rig.Model.SetParameters(rig.Pick(camera.Id));
        tiktok.Release.Set();
        await stale;

        Assert.Null(rig.Model.State.View);
    }

    private sealed class GatedTikTok(FakeTikTokLayout inner) : ITikTokLayout
    {
        private int _armed;

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public int EnteredOnThread { get; private set; }

        public string? Editing => inner.Editing;

        public string? Problem => inner.Problem;

        public TikTokLayoutView? View
        {
            get
            {
                var view = inner.View;
                if (Interlocked.Exchange(ref _armed, 0) == 1)
                {
                    EnteredOnThread = Environment.CurrentManagedThreadId;
                    Entered.Set();
                    Release.Wait(TimeSpan.FromSeconds(10));
                }

                return view;
            }
        }

        public event EventHandler? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Raise() => inner.RaiseChanged();

        public Task EditAsync(string? sceneName, CancellationToken cancellationToken = default) => inner.EditAsync(sceneName, cancellationToken);

        public Task<TikTokLayoutView?> GetAsync(string sceneName, CancellationToken cancellationToken = default) => inner.GetAsync(sceneName, cancellationToken);

        public Task ApplyAsync(string sceneName, IReadOnlyList<TikTokItemChange> changes, CancellationToken cancellationToken = default) => inner.ApplyAsync(sceneName, changes, cancellationToken);
    }

    private sealed class Rig : IDisposable
    {
        private readonly LayoutHistory _history;
        private readonly UndoHistory _global;
        private readonly LayoutLibrary _library;

        public Rig(ObsStudioService studio, FakeTimeProvider time, string root, ITikTokLayout? tikTokLayout = null)
        {
            var paths = AppPaths.ForRoot(root);
            paths.EnsureCreated();
            var tiktok = tikTokLayout ?? new FakeTikTokLayout(studio);
            _global = new UndoHistory(time, NullLogger<UndoHistory>.Instance, null);
            _history = new LayoutHistory(studio, time, NullLogger<LayoutHistory>.Instance, tiktok, _global);
            _library = new LayoutLibrary(paths, NullLogger<LayoutLibrary>.Instance);
            Model = new ArrangeToolsModel(
                studio, _history, _global, _library, new LayoutLibraryChanges(_library, _global), tiktok,
                new RecordingSettings(), time, NullLogger<ArrangeToolsModel>.Instance);
        }

        public ArrangeToolsModel Model { get; }

        public ArrangeParameters Pick(int id) =>
            new("Scene", LayoutPicture.Main, LayoutSelection.One(id), true, true, false, false);

        public void Dispose()
        {
            Model.Dispose();
            _history.Dispose();
            _global.Dispose();
        }
    }
}
