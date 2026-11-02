using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Sounds;

/// <summary>
/// What the open pop-out soundboard shows and does: clicking a sound plays it exactly as the Soundboard page does, she
/// can switch boards (a deleted one falls back to her first), and it only redraws when something she can see changed.
/// </summary>
public sealed class SoundboardWindowModelTests
{
    private readonly FakeStudio _studio = new();
    private readonly FakeEvents _events = new();
    private readonly SoundboardWindowControllerTests.CountingSettings _settings = new();
    private readonly FakeKeys _keys = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-23T19:30:00-07:00", CultureInfo.InvariantCulture));

    [Fact]
    public void It_shows_her_first_board_when_she_hasnt_picked_one()
    {
        using var model = NewModel();

        Assert.Equal("b1", model.View.BoardId);
        Assert.Equal(["s1", "s2"], model.View.Sounds.Select(s => s.Id).ToArray());
        Assert.Equal(SoundboardWindowPresenter.View(_studio.Current, null, _keys.State, _time.GetUtcNow()), model.View);
    }

    [Fact]
    public void It_shows_the_board_she_picked_last_time()
    {
        _settings.Update(s => s.SoundboardWindow.BoardId = "b2");

        using var model = NewModel();

        Assert.Equal("b2", model.View.BoardId);
        Assert.Equal(["s3"], model.View.Sounds.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void A_board_she_has_deleted_since_falls_back_to_her_first_board()
    {
        _settings.Update(s => s.SoundboardWindow.BoardId = "deleted");

        using var model = NewModel();

        Assert.Equal("b1", model.View.BoardId);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void When_the_board_showing_is_deleted_her_first_board_shows_and_with_none_left_it_says_so()
    {
        using var model = NewModel();
        model.SelectBoard("b2");
        var changes = 0;
        model.Changed += (_, _) => changes++;

        _studio.Current.Soundboards.RemoveAll(b => b.Id == "b2");
        _studio.Raise(StudioAreas.Soundboards);

        Assert.Equal("b1", model.View.BoardId);
        Assert.Equal(["b1", "b3"], model.View.Boards.Select(b => b.Id).ToArray());
        Assert.Equal(1, changes);

        _studio.Current.Soundboards.Clear();
        _studio.Raise(StudioAreas.Soundboards);

        Assert.Null(model.View.BoardId);
        Assert.Empty(model.View.Boards);
        Assert.Empty(model.View.Sounds);
        Assert.Equal(SoundboardWindowPresenter.NoBoards, model.View.Empty);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Clicking_a_sound_plays_it_the_way_the_Soundboard_page_does()
    {
        using var model = NewModel();

        Assert.True(model.Play("s2"));

        // PlaySound is what the Soundboard page's buttons use, so "On stream" and "Only me" still decide where it plays.
        Assert.Equal(["s2"], _events.Played);
        Assert.Equal(0, _events.Previews);
        Assert.Equal(0, _events.StopAlls);
    }

    [Fact]
    public void A_sound_deleted_meanwhile_doesnt_play()
    {
        using var model = NewModel();

        Assert.False(model.Play("deleted"));
        Assert.False(model.Play(""));
        Assert.False(model.Play(null!));

        Assert.Empty(_events.Played);
    }

    [Fact]
    public void Stop_all_stops_every_sound()
    {
        using var model = NewModel();

        model.StopAll();

        Assert.Equal(1, _events.StopAlls);
        Assert.Empty(_events.Played);
    }

    [Fact]
    public void Picking_a_board_shows_it_and_remembers_it_once()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;

        model.SelectBoard("b2");
        model.SelectBoard("b2");

        Assert.Equal("b2", model.View.BoardId);
        Assert.Equal([false, true, false], model.View.Boards.Select(b => b.Selected).ToArray());
        Assert.Equal(["s3"], model.View.Sounds.Select(s => s.Id).ToArray());
        Assert.Equal("b2", _settings.Current.SoundboardWindow.BoardId);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Picking_the_board_that_is_showing_remembers_it_without_redrawing()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;

        model.SelectBoard("b1");

        Assert.Equal(0, changes);
        Assert.Equal("b1", _settings.Current.SoundboardWindow.BoardId);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void Picking_a_board_that_isnt_there_does_nothing()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;

        model.SelectBoard("deleted");
        model.SelectBoard("");
        model.SelectBoard(null!);

        Assert.Equal("b1", model.View.BoardId);
        Assert.Null(_settings.Current.SoundboardWindow.BoardId);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void It_still_switches_boards_when_it_cant_remember_which()
    {
        using var model = NewModel();
        _settings.Fail = true;

        model.SelectBoard("b2");

        Assert.Equal("b2", model.View.BoardId);
        Assert.Null(_settings.Current.SoundboardWindow.BoardId);
    }

    [Fact]
    public void It_only_redraws_when_something_she_can_see_changed()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;

        // Her sounds were saved, but nothing on the window looks different.
        _studio.Raise(StudioAreas.Soundboards);
        _studio.Current.Soundboards[0].Sounds[0].Volume = 0.3;
        _studio.Current.SoundsOnStream = false;
        _studio.Raise(StudioAreas.Soundboards);
        Assert.False(model.Refresh());
        Assert.Equal(0, changes);

        // She renamed a sound.
        _studio.Current.Soundboards[0].Sounds[0].Name = "Big air horn";
        _studio.Raise(StudioAreas.Soundboards);

        Assert.Equal(1, changes);
        Assert.Equal("Big air horn", model.View.Sounds[0].Name);
    }

    [Fact]
    public void Other_parts_of_the_studio_changing_dont_make_it_look_again()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;
        _studio.Current.Soundboards[0].Sounds[0].Name = "Big air horn";

        _studio.Raise(StudioAreas.Stickers);
        _studio.Raise(StudioAreas.Chat);

        Assert.Equal(0, changes);
        Assert.Equal("Air horn", model.View.Sounds[0].Name);

        // Everything changed at once (a backup was loaded, say).
        _studio.Raise(StudioAreas.All);

        Assert.Equal(1, changes);
        Assert.Equal("Big air horn", model.View.Sounds[0].Name);
    }

    [Fact]
    public void Its_keys_line_follows_her_sound_keys()
    {
        using var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;
        Assert.Equal(SoundKeysPresenter.ShortOff, model.View.KeysStatus);
        Assert.True(model.View.ShowsTest);
        Assert.Equal(SoundKeysPresenter.TestLabel, model.View.TestLabel);

        _keys.Set(new SoundKeysState(true, null, null));
        Assert.Equal(1, changes);
        Assert.Equal(SoundKeysPresenter.ShortLive, model.View.KeysStatus);
        Assert.False(model.View.ShowsTest);

        _keys.Set(new SoundKeysState(false, _time.GetUtcNow().AddMinutes(1), null));
        Assert.Equal(2, changes);
        Assert.Equal(SoundKeysPresenter.ShortGrace, model.View.KeysStatus);

        _keys.Set(SoundKeysState.Off);
        Assert.Equal(3, changes);
        Assert.Equal(SoundKeysPresenter.ShortOff, model.View.KeysStatus);

        // The same again doesn't redraw.
        _keys.Set(SoundKeysState.Off);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void While_she_tests_her_keys_the_countdown_redraws_only_when_the_seconds_change()
    {
        using var model = NewModel();
        _keys.Set(new SoundKeysState(false, null, _time.GetUtcNow().AddMinutes(10)));
        var changes = 0;
        model.Changed += (_, _) => changes++;
        Assert.Equal("Testing sound keys: 10:00 left", model.View.KeysStatus);
        Assert.True(model.View.Testing);
        Assert.Equal(SoundKeysPresenter.StopTestLabel, model.View.TestLabel);

        _time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.False(model.Refresh());
        Assert.Equal(0, changes);

        _time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.True(model.Refresh());
        Assert.Equal(1, changes);
        Assert.Equal("Testing sound keys: 9:59 left", model.View.KeysStatus);
    }

    [Fact]
    public void The_test_button_starts_her_key_test_and_stops_it()
    {
        using var model = NewModel();

        model.ToggleTest();
        Assert.Equal((1, 0), (_keys.Starts, _keys.Stops));

        _keys.Set(new SoundKeysState(false, null, _time.GetUtcNow().AddMinutes(10)));
        model.ToggleTest();
        Assert.Equal((1, 1), (_keys.Starts, _keys.Stops));
    }

    [Fact]
    public void Once_it_is_closed_it_stops_listening_and_never_redraws()
    {
        var model = NewModel();
        var changes = 0;
        model.Changed += (_, _) => changes++;

        model.Dispose();

        Assert.False(_studio.HasListeners);
        Assert.False(_keys.HasListeners);
        _studio.Current.Soundboards[0].Sounds[0].Name = "Big air horn";
        Assert.False(model.Refresh());
        model.SelectBoard("b2");
        Assert.Equal(0, changes);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal("b1", model.View.BoardId);
    }

    [Fact]
    public void It_needs_its_parts()
    {
        var log = NullLogger.Instance;

        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(null!, _events, _settings, _keys, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(_studio, null!, _settings, _keys, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(_studio, _events, null!, _keys, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(_studio, _events, _settings, null!, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(_studio, _events, _settings, _keys, null!, log));
        Assert.Throws<ArgumentNullException>(() => new SoundboardWindowModel(_studio, _events, _settings, _keys, _time, null!));
    }

    private SoundboardWindowModel NewModel() => new(_studio, _events, _settings, _keys, _time, NullLogger.Instance);

    private sealed class FakeStudio : IStudioStateProvider
    {
        public StudioState Current { get; } = new()
        {
            Soundboards =
            {
                new Soundboard
                {
                    Id = "b1",
                    Name = "Soundboard",
                    Sounds =
                    {
                        new SoundItem { Id = "s1", Name = "Air horn", Hotkey = "Ctrl+Alt+Digit1" },
                        new SoundItem { Id = "s2", Name = "Applause" },
                    },
                },
                new Soundboard { Id = "b2", Name = "Raid", Sounds = { new SoundItem { Id = "s3", Name = "Drum roll" } } },
                new Soundboard { Id = "b3", Name = "Empty" },
            },
        };

        public bool HasListeners => Changed is not null;

        public event EventHandler<StudioChangedEventArgs>? Changed;

        public void Raise(string area) => Changed?.Invoke(this, new StudioChangedEventArgs(area));
    }

    private sealed class FakeEvents : IStudioEvents
    {
        public List<string> Played { get; } = [];

        public int Previews { get; private set; }

        public int StopAlls { get; private set; }

        public void PlaySound(string soundId) => Played.Add(soundId);

        public void PreviewSound(string soundId) => Previews++;

        public void StopAllSounds() => StopAlls++;

        public void Celebrate(string goalId)
        {
        }
    }

    private sealed class FakeKeys : ISoundKeys
    {
        public SoundKeysState State { get; private set; } = SoundKeysState.Off;

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public bool HasListeners => Changed is not null;

        public event EventHandler? Changed;

        public void Set(SoundKeysState state)
        {
            State = state;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void StartTest() => Starts++;

        public void StopTest() => Stops++;
    }
}
