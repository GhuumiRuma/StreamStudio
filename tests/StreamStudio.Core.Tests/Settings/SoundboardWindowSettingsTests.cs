using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Settings;

/// <summary>
/// 0.10.0's pop-out soundboard settings: closed with no board or spot picked to begin with, everything about it kept
/// across a restart (but never a key test), and the limits that keep a damaged file from losing the window or pointing
/// it at a board that can't exist.
/// </summary>
public sealed class SoundboardWindowSettingsTests : IDisposable
{
    // Her 0.9.0 settings (synthetic): Ctrl+M mutes her mic, the chat window has Ctrl+Alt+C, and nothing about the pop-out soundboard yet.
    private const string Her090Settings = """
        {
          "schemaVersion": 1,
          "firstRunCompleted": true,
          "closeWindow": "quit",
          "secureServersApplied": true,
          "chatWindowShortcutApplied": true,
          "videoEngine": "builtIn",
          "hotkeys": { "stopAllSounds": null, "clearScreen": null, "muteMic": "Ctrl+KeyM", "goLive": null, "stopStreaming": null, "chatWindow": "Ctrl+Alt+KeyC", "scenes": {}, "sources": {} },
          "chatPanel": { "collapsed": false, "dismissedNotes": [] },
          "chatWindow": { "open": false, "locked": true, "background": 0.4, "textSize": 16 },
          "window": { "left": 0, "top": 0, "width": 1600, "height": 1000, "maximized": true }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-soundboardwindow-" + Guid.NewGuid().ToString("N"));

    private AppPaths Paths => AppPaths.ForRoot(_root);

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_new_install_starts_with_it_closed_on_the_first_board_in_its_default_spot()
    {
        Paths.EnsureCreated();

        var window = new SettingsService(Paths, NullLogger<SettingsService>.Instance).Current.SoundboardWindow;

        Assert.False(window.Open);
        Assert.Null(window.BoardId);
        Assert.Null(window.Placement);
    }

    [Fact]
    public void Her_090_settings_get_it_closed_and_keep_everything_else()
    {
        var service = Load(Her090Settings);
        var settings = service.Current;

        Assert.Null(service.LoadWarning);
        Assert.False(settings.SoundboardWindow.Open);
        Assert.Null(settings.SoundboardWindow.BoardId);
        Assert.Null(settings.SoundboardWindow.Placement);
        Assert.Equal("Ctrl+KeyM", settings.Hotkeys.MuteMic);
        Assert.Equal("Ctrl+Alt+KeyC", settings.Hotkeys.ChatWindow);
        Assert.False(settings.ChatWindow.Open);
        Assert.Equal(CloseWindowAction.Quit, settings.CloseWindow);
        Assert.True(settings.Window!.Maximized);
    }

    [Fact]
    public void Everything_about_it_survives_a_restart_but_a_key_test_is_never_saved()
    {
        var service = Load(Her090Settings);

        service.Update(s =>
        {
            s.SoundboardWindow.Open = true;
            s.SoundboardWindow.BoardId = "b2";
            s.SoundboardWindow.Placement = new WindowPlacement { Left = 100, Top = -1800, Width = 540, Height = 480 };
        });
        using var saved = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
        var window = Reload().Current.SoundboardWindow;

        var section = saved.RootElement.GetProperty("soundboardWindow");
        Assert.Equal(["boardId", "open", "placement"], section.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.True(window.Open);
        Assert.Equal("b2", window.BoardId);
        Assert.Equal((100d, -1800d, 540d, 480d), (window.Placement!.Left, window.Placement.Top, window.Placement.Width, window.Placement.Height));
        Assert.False(window.Placement.Maximized);
    }

    [Fact]
    public void A_real_board_id_is_kept_and_spaces_around_one_are_dropped()
    {
        var real = StudioIds.New();

        Assert.Equal(real, Normalized(real));
        Assert.Equal("b2", Normalized("  b2 "));
        Assert.Equal("Raid board", Normalized("Raid board"));
    }

    [Fact]
    public void A_board_id_that_cant_be_one_is_forgotten_so_her_first_board_shows()
    {
        Assert.Null(Normalized(null));
        Assert.Null(Normalized(""));
        Assert.Null(Normalized("   "));
        Assert.Null(Normalized("b\u00012"));
        Assert.Null(Normalized("b\n2"));
        Assert.Null(Normalized("b2\u007F"));
    }

    [Fact]
    public void A_board_id_longer_than_any_real_one_is_forgotten()
    {
        var longest = new string('b', SoundboardWindowSettings.MaxBoardIdLength);

        Assert.Equal(128, SoundboardWindowSettings.MaxBoardIdLength);
        Assert.Equal(longest, Normalized(longest));
        Assert.Null(Normalized(longest + "b"));
    }

    [Fact]
    public void A_damaged_board_id_in_her_file_is_forgotten_and_the_rest_is_kept()
    {
        var service = Load($$"""{ "schemaVersion": 1, "soundboardWindow": { "open": true, "boardId": "{{new string('x', 500)}}", "placement": { "left": 100, "top": 200, "width": 360, "height": 320 } } }""");

        Assert.Null(service.LoadWarning);
        Assert.Null(service.Current.SoundboardWindow.BoardId);
        Assert.True(service.Current.SoundboardWindow.Open);
        Assert.NotNull(service.Current.SoundboardWindow.Placement);
    }

    [Theory]
    [InlineData(1e9, 0d, 360d, 320d)]
    [InlineData(0d, -100001d, 360d, 320d)]
    [InlineData(0d, 0d, 0d, 320d)]
    [InlineData(0d, 0d, 360d, -5d)]
    [InlineData(0d, 0d, 200000d, 320d)]
    [InlineData(0d, 0d, 360d, 100001d)]
    public void A_damaged_spot_is_forgotten_so_it_opens_in_its_default_spot(double left, double top, double width, double height)
    {
        var service = Load($$"""{ "schemaVersion": 1, "soundboardWindow": { "open": true, "boardId": "b2", "placement": { "left": {{Json(left)}}, "top": {{Json(top)}}, "width": {{Json(width)}}, "height": {{Json(height)}} } } }""");

        Assert.Null(service.LoadWarning);
        Assert.Null(service.Current.SoundboardWindow.Placement);
        Assert.True(service.Current.SoundboardWindow.Open);
        Assert.Equal("b2", service.Current.SoundboardWindow.BoardId);
    }

    [Fact]
    public void Numbers_that_arent_numbers_are_forgotten()
    {
        foreach (var placement in new[]
        {
            new WindowPlacement { Left = double.NaN, Top = 0, Width = 360, Height = 320 },
            new WindowPlacement { Left = 0, Top = double.NegativeInfinity, Width = 360, Height = 320 },
            new WindowPlacement { Left = 0, Top = 0, Width = double.PositiveInfinity, Height = 320 },
            new WindowPlacement { Left = 0, Top = 0, Width = 360, Height = double.NaN },
        })
        {
            var settings = new AppSettings { SoundboardWindow = new SoundboardWindowSettings { Placement = placement } };

            SettingsService.Normalize(settings);

            Assert.Null(settings.SoundboardWindow.Placement);
        }
    }

    [Fact]
    public void A_spot_on_her_screen_above_is_kept_and_never_maximized()
    {
        var service = Load("""{ "schemaVersion": 1, "soundboardWindow": { "placement": { "left": -169, "top": -2160, "width": 540, "height": 480, "maximized": true } } }""");

        var placement = service.Current.SoundboardWindow.Placement!;
        Assert.Equal((-169d, -2160d, 540d, 480d), (placement.Left, placement.Top, placement.Width, placement.Height));
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void The_furthest_spot_and_the_biggest_size_still_count()
    {
        var service = Load("""{ "schemaVersion": 1, "soundboardWindow": { "placement": { "left": -100000, "top": 100000, "width": 100000, "height": 1 } } }""");

        var placement = service.Current.SoundboardWindow.Placement!;
        Assert.Equal((-100000d, 100000d, 100000d, 1d), (placement.Left, placement.Top, placement.Width, placement.Height));
    }

    [Fact]
    public void A_missing_section_gets_the_defaults()
    {
        var service = Load("""{ "schemaVersion": 1, "soundboardWindow": null }""");

        Assert.Null(service.LoadWarning);
        Assert.NotNull(service.Current.SoundboardWindow);
        Assert.False(service.Current.SoundboardWindow.Open);
        Assert.Null(service.Current.SoundboardWindow.BoardId);
        Assert.Null(service.Current.SoundboardWindow.Placement);
    }

    [Fact]
    public void Normalizing_twice_changes_nothing()
    {
        var settings = new AppSettings
        {
            SoundboardWindow = new SoundboardWindowSettings
            {
                Open = true,
                BoardId = " b2 ",
                Placement = new WindowPlacement { Left = 100, Top = -1800, Width = 540, Height = 480, Maximized = true },
            },
        };

        SettingsService.Normalize(settings);
        SettingsService.Normalize(settings);

        var window = settings.SoundboardWindow;
        Assert.True(window.Open);
        Assert.Equal("b2", window.BoardId);
        Assert.Equal((100d, -1800d, 540d, 480d), (window.Placement!.Left, window.Placement.Top, window.Placement.Width, window.Placement.Height));
        Assert.False(window.Placement.Maximized);
    }

    private static string? Normalized(string? boardId)
    {
        var settings = new AppSettings { SoundboardWindow = new SoundboardWindowSettings { BoardId = boardId } };
        SettingsService.Normalize(settings);
        return settings.SoundboardWindow.BoardId;
    }

    private static string Json(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private SettingsService Reload() => new(Paths, NullLogger<SettingsService>.Instance);

    private SettingsService Load(string json)
    {
        var paths = Paths;
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, json);
        return new SettingsService(paths, NullLogger<SettingsService>.Instance);
    }
}
