using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds;

namespace StreamStudio.Core.Tests.Sounds;

/// <summary>
/// The pop-out soundboard, apart from drawing it: it opens only when she pops it out, closes, and opens again next
/// time when it was open as Stream Studio quit. The window itself is a fake.
/// </summary>
public sealed class SoundboardWindowControllerTests
{
    private readonly FakeHost _host = new();
    private readonly CountingSettings _settings = new();

    [Fact]
    public void It_starts_closed()
    {
        using var window = NewWindow();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.True(_host.HasListeners);
    }

    [Fact]
    public void Popping_it_out_shows_it_and_remembers_it_once()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Open();
        window.Open();

        Assert.True(window.IsOpen);
        Assert.Equal([true], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Closing_it_hides_it_and_it_stays_closed_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Close();
        window.Close();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.False(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Closing_it_when_it_isnt_open_does_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Close();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void The_pop_out_button_and_the_tray_toggle_it()
    {
        using var window = NewWindow();

        window.Toggle();
        Assert.True(window.IsOpen);
        Assert.True(_settings.Current.SoundboardWindow.Open);

        window.Toggle();
        Assert.False(window.IsOpen);
        Assert.False(_settings.Current.SoundboardWindow.Open);

        Assert.Equal([true, false], _host.Applied);
        Assert.Equal(2, _settings.Updates);
    }

    [Fact]
    public void It_opens_again_at_start_when_it_was_open_as_Stream_Studio_quit()
    {
        _settings.Update(s => s.SoundboardWindow.Open = true);
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.RestoreAtStart();

        Assert.True(window.IsOpen);
        Assert.Equal([true], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void It_stays_closed_at_start_when_she_closed_it()
    {
        using var window = NewWindow();

        window.RestoreAtStart();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
    }

    [Fact]
    public void Quitting_closes_it_but_it_opens_again_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);

        // Nothing opens it again, or changes what's remembered, while Stream Studio is closing.
        window.Open();
        window.Toggle();
        window.RestoreAtStart();
        _host.PressClose();
        _host.WindowsClosedIt();
        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Quitting_while_it_is_closed_keeps_it_closed_next_time()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.False(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Its_close_button_closes_it_and_it_stays_closed_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.PressClose();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.False(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void When_Windows_closes_it_it_still_opens_again_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.WindowsClosedIt();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);

        // She can pop it out again straight away. It's still remembered as open, so there's nothing to save.
        window.Open();

        Assert.True(window.IsOpen);
        Assert.Equal([true, false, true], _host.Applied);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void The_window_closing_when_it_isnt_open_does_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.WindowsClosedIt();
        _host.PressClose();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void It_still_opens_and_closes_when_it_cant_be_remembered()
    {
        using var window = NewWindow();
        _settings.Fail = true;

        window.Open();
        Assert.True(window.IsOpen);

        window.Close();
        Assert.False(window.IsOpen);

        Assert.Equal([true, false], _host.Applied);
        Assert.Equal(0, _settings.Updates);
    }

    [Fact]
    public async Task Opening_and_closing_from_many_threads_ends_with_the_window_and_what_is_remembered_agreeing()
    {
        using var window = NewWindow();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
        {
            for (var n = 0; n < 200; n++)
            {
                switch ((thread + n) % 3)
                {
                    case 0: window.Open(); break;
                    case 1: window.Close(); break;
                    default: window.Toggle(); break;
                }
            }
        })));

        // The window is only told about real changes, in order, and ends up the way the controller says.
        Assert.True(_host.Applied[0]);
        for (var i = 1; i < _host.Applied.Count; i++)
        {
            Assert.NotEqual(_host.Applied[i - 1], _host.Applied[i]);
        }

        Assert.Equal(window.IsOpen, _host.Applied[^1]);
        Assert.Equal(window.IsOpen, _settings.Current.SoundboardWindow.Open);
    }

    [Fact]
    public void Once_disposed_it_stops_listening_to_the_window_and_changes_nothing()
    {
        var window = NewWindow();
        window.Open();

        window.Dispose();

        Assert.False(_host.HasListeners);
        window.Close();
        window.Toggle();
        window.CloseForQuit();
        Assert.Equal([true], _host.Applied);
        Assert.True(_settings.Current.SoundboardWindow.Open);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void It_needs_its_parts()
    {
        var logger = NullLogger<SoundboardWindowController>.Instance;

        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowController(null!, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowController(_settings, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowController(_settings, _host, null!));
    }

    private SoundboardWindowController NewWindow() => new(_settings, _host, NullLogger<SoundboardWindowController>.Instance);

    private sealed class FakeHost : ISoundboardWindowHost
    {
        public List<bool> Applied { get; } = [];

        public bool HasListeners => CloseRequested is not null || ClosedUnexpectedly is not null;

        public event EventHandler? CloseRequested;

        public event EventHandler? ClosedUnexpectedly;

        public void Apply(bool open) => Applied.Add(open);

        public void PressClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

        public void WindowsClosedIt() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Like the real settings: each change makes a new copy. Counts the saves.</summary>
    internal sealed class CountingSettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();

        public string? LoadWarning => null;

        public int Updates { get; private set; }

        public bool Fail { get; set; }

        public event EventHandler? Changed;

        public AppSettings Update(Action<AppSettings> mutate)
        {
            if (Fail) throw new IOException("The disk is full.");
            var next = StudioJson.DeepClone(Current);
            mutate(next);
            Current = next;
            Updates++;
            Changed?.Invoke(this, EventArgs.Empty);
            return next;
        }
    }
}
