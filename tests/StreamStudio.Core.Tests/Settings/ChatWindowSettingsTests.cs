using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Settings;

/// <summary>
/// 0.9.0's chat window settings: what it starts with, the Ctrl+Alt+C shortcut that existing settings files get once
/// (and that stays cleared or changed the way she leaves it), and the limits that keep a damaged file from making the
/// window unreadable or lost.
/// </summary>
public sealed class ChatWindowSettingsTests : IDisposable
{
    // Her 0.8.0 settings (synthetic): X quits, Ctrl+M mutes her mic, and nothing about the chat window yet.
    private const string Her080Settings = """
        {
          "schemaVersion": 1,
          "firstRunCompleted": true,
          "closeWindow": "quit",
          "secureServersApplied": true,
          "videoEngine": "builtIn",
          "hotkeys": { "stopAllSounds": null, "clearScreen": null, "muteMic": "Ctrl+KeyM", "goLive": null, "stopStreaming": null, "scenes": {}, "sources": {} },
          "chatPanel": { "collapsed": false, "dismissedNotes": [] },
          "window": { "left": 0, "top": 0, "width": 1600, "height": 1000, "maximized": true }
        }
        """;

    // Her 0.7.0 settings (synthetic). Her installed 0.8.0 was never opened, so 0.9.0's first start reads the file 0.7.0
    // wrote: Twitch still on the old default server, and neither 0.8.0's nor 0.9.0's one-time change made yet.
    private const string Her070Settings = """
        {
          "schemaVersion": 1,
          "firstRunCompleted": true,
          "closeWindow": "quit",
          "videoEngine": "builtIn",
          "hotkeys": { "stopAllSounds": null, "clearScreen": null, "muteMic": "Ctrl+KeyM", "goLive": null, "stopStreaming": null, "scenes": {}, "sources": {} },
          "chatPanel": { "collapsed": false, "dismissedNotes": [] },
          "destinations": [
            { "id": "twitch", "kind": "twitch", "displayName": "Twitch", "enabled": true, "serverUrl": "rtmp://live.twitch.tv/app", "mode": "copy" },
            { "id": "tiktok", "kind": "tikTok", "displayName": "TikTok", "enabled": true, "serverUrl": "rtmp://push-rtmp.tiktok.example/game/", "mode": "vertical" }
          ],
          "window": { "left": 0, "top": 0, "width": 1600, "height": 1000, "maximized": true }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-chatwindow-" + Guid.NewGuid().ToString("N"));

    private AppPaths Paths => AppPaths.ForRoot(_root);

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_new_install_starts_with_the_window_closed_locked_and_ctrl_alt_c()
    {
        Paths.EnsureCreated();

        var settings = new SettingsService(Paths, NullLogger<SettingsService>.Instance).Current;

        Assert.False(settings.ChatWindow.Open);
        Assert.True(settings.ChatWindow.Locked);
        Assert.Equal(0.4, settings.ChatWindow.Background);
        Assert.Equal(16, settings.ChatWindow.TextSize);
        Assert.Null(settings.ChatWindow.Placement);
        Assert.Equal("Ctrl+Alt+KeyC", settings.Hotkeys.ChatWindow);
        Assert.True(settings.ChatWindowShortcutApplied);
    }

    [Fact]
    public void The_defaults_are_the_ones_she_was_told_about()
    {
        var window = new ChatWindowSettings();

        Assert.Equal("Ctrl+Alt+KeyC", HotkeySettings.DefaultChatWindow);
        Assert.True(HotkeyGesture.TryParse(HotkeySettings.DefaultChatWindow, out var gesture, out _));
        Assert.Equal("Ctrl + Alt + C", gesture.ToFriendlyString());
        Assert.Null(new HotkeySettings().ChatWindow);
        Assert.False(window.Open);
        Assert.True(window.Locked);
        Assert.Equal(ChatWindowSettings.DefaultBackground, window.Background);
        Assert.Equal(ChatWindowSettings.DefaultTextSize, window.TextSize);
        Assert.Equal((0d, 0.9), (ChatWindowSettings.MinBackground, ChatWindowSettings.MaxBackground));
        Assert.Equal((12d, 32d), (ChatWindowSettings.MinTextSize, ChatWindowSettings.MaxTextSize));
    }

    [Fact]
    public void Her_080_settings_get_ctrl_alt_c_and_keep_everything_else()
    {
        var service = Load(Her080Settings);
        var settings = service.Current;

        Assert.Null(service.LoadWarning);
        Assert.Equal("Ctrl+Alt+KeyC", settings.Hotkeys.ChatWindow);
        Assert.True(settings.ChatWindowShortcutApplied);
        Assert.Equal("Ctrl+KeyM", settings.Hotkeys.MuteMic);
        Assert.Equal(CloseWindowAction.Quit, settings.CloseWindow);
        Assert.True(settings.FirstRunCompleted);
        Assert.True(settings.SecureServersApplied);
        Assert.Equal(VideoEngineKind.BuiltIn, settings.VideoEngine);
        Assert.True(settings.Window!.Maximized);
        Assert.False(settings.ChatWindow.Open);
        Assert.True(settings.ChatWindow.Locked);
        Assert.Null(settings.ChatWindow.Placement);

        // Its keys are only taken while the chat window is open.
        Assert.Equal(["app:mute-mic"], HotkeyBindingMapper.CreateBindings(new StudioState(), settings.Hotkeys).Select(b => b.Id).ToArray());
        var ids = HotkeyBindingMapper.CreateBindings(new StudioState(), settings.Hotkeys, chatWindowOpen: true).Select(b => b.Id).ToArray();
        Assert.Equal(["app:mute-mic", HotkeyBindingMapper.ChatWindowId], ids);
    }

    [Fact]
    public void Her_070_settings_get_the_secure_servers_and_ctrl_alt_c_at_the_same_first_start()
    {
        var first = Load(Her070Settings);
        var settings = first.Current;

        Assert.Null(first.LoadWarning);
        Assert.True(settings.SecureServersApplied);
        Assert.Equal(DestinationSettings.TwitchDefaultServer, Server(settings, DestinationSettings.TwitchId));
        Assert.Equal("rtmp://push-rtmp.tiktok.example/game/", Server(settings, DestinationSettings.TikTokId));
        Assert.True(settings.ChatWindowShortcutApplied);
        Assert.Equal("Ctrl+Alt+KeyC", settings.Hotkeys.ChatWindow);
        Assert.Equal("Ctrl+KeyM", settings.Hotkeys.MuteMic);
        Assert.Equal(CloseWindowAction.Quit, settings.CloseWindow);
        Assert.False(settings.ChatWindow.Open);

        // Both are saved with her next change (clearing the shortcut, here), and the cleared shortcut stays cleared.
        first.Update(s => s.Hotkeys.ChatWindow = null);
        using var saved = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
        var again = Reload();

        Assert.True(saved.RootElement.GetProperty("secureServersApplied").GetBoolean());
        Assert.True(saved.RootElement.GetProperty("chatWindowShortcutApplied").GetBoolean());
        Assert.Equal(DestinationSettings.TwitchDefaultServer, Server(again.Current, DestinationSettings.TwitchId));
        Assert.Null(again.Current.Hotkeys.ChatWindow);
        Assert.Equal("Ctrl+KeyM", again.Current.Hotkeys.MuteMic);
    }

    [Fact]
    public void The_shortcut_is_saved_with_her_next_change_and_survives_a_restart()
    {
        var first = Load(Her080Settings);

        first.Update(s => s.ChatPanel.Collapsed = true);
        using var saved = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
        var again = Reload();

        Assert.True(saved.RootElement.GetProperty("chatWindowShortcutApplied").GetBoolean());
        Assert.Equal("Ctrl+Alt+KeyC", saved.RootElement.GetProperty("hotkeys").GetProperty("chatWindow").GetString());
        Assert.Equal("Ctrl+Alt+KeyC", again.Current.Hotkeys.ChatWindow);
        Assert.True(again.Current.ChatPanel.Collapsed);
    }

    [Fact]
    public void Until_she_changes_something_the_shortcut_is_given_again_at_each_start()
    {
        Load(Her080Settings);

        var again = Reload();

        Assert.Equal("Ctrl+Alt+KeyC", again.Current.Hotkeys.ChatWindow);
        Assert.DoesNotContain("chatWindowShortcutApplied", File.ReadAllText(Paths.SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_shortcut_she_clears_stays_cleared()
    {
        var service = Load(Her080Settings);

        // The Shortcuts page's clear button saves null.
        service.Update(s => s.Hotkeys.ChatWindow = null);
        var afterRestart = Reload();
        afterRestart.Update(s => s.ChatWindow.TextSize = 20);
        var afterAnotherChange = Reload();

        Assert.Null(service.Current.Hotkeys.ChatWindow);
        Assert.Null(afterRestart.Current.Hotkeys.ChatWindow);
        Assert.Null(afterAnotherChange.Current.Hotkeys.ChatWindow);
        Assert.True(afterAnotherChange.Current.ChatWindowShortcutApplied);
        Assert.Equal(20, afterAnotherChange.Current.ChatWindow.TextSize);
        Assert.DoesNotContain(HotkeyBindingMapper.CreateBindings(new StudioState(), afterAnotherChange.Current.Hotkeys, chatWindowOpen: true), b => b.Id == HotkeyBindingMapper.ChatWindowId);
    }

    [Fact]
    public void A_shortcut_she_changes_is_kept()
    {
        var service = Load(Her080Settings);

        service.Update(s => s.Hotkeys.ChatWindow = "Ctrl+Shift+F9");

        Assert.Equal("Ctrl+Shift+F9", Reload().Current.Hotkeys.ChatWindow);
    }

    [Fact]
    public void A_file_that_already_has_a_chat_window_shortcut_keeps_it()
    {
        var service = Load("""{ "schemaVersion": 1, "hotkeys": { "chatWindow": "Ctrl+Alt+F10" } }""");

        Assert.Equal("Ctrl+Alt+F10", service.Current.Hotkeys.ChatWindow);
        Assert.True(service.Current.ChatWindowShortcutApplied);
    }

    [Fact]
    public void A_file_where_it_was_already_set_up_and_then_cleared_stays_cleared()
    {
        var service = Load("""{ "schemaVersion": 1, "chatWindowShortcutApplied": true, "hotkeys": { "muteMic": "Ctrl+KeyM", "chatWindow": null } }""");

        Assert.Null(service.Current.Hotkeys.ChatWindow);
    }

    [Theory]
    [InlineData("Ctrl+Alt+KeyC")]
    [InlineData("Control+Alt+C")]
    [InlineData("ctrl + alt + keyc")]
    [InlineData("Alt+Ctrl+C")]
    public void When_another_app_wide_shortcut_already_uses_ctrl_alt_c_the_chat_window_gets_none(string keys)
    {
        foreach (var give in new Action<HotkeySettings>[]
        {
            h => h.StopAllSounds = keys,
            h => h.ClearScreen = keys,
            h => h.MuteMic = keys,
            h => h.GoLive = keys,
            h => h.StopStreaming = keys,
            h => h.Scenes["Just Chatting"] = keys,
            h => h.Sources["Gameplay"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["Camera"] = keys },
        })
        {
            var settings = new AppSettings();
            give(settings.Hotkeys);

            SettingsService.Normalize(settings);

            Assert.Null(settings.Hotkeys.ChatWindow);
            Assert.True(settings.ChatWindowShortcutApplied);
        }
    }

    [Theory]
    [InlineData("Ctrl+Alt+Shift+KeyC")]
    [InlineData("Ctrl+KeyC")]
    [InlineData("Alt+KeyC")]
    [InlineData("Ctrl+Alt+KeyV")]
    [InlineData("not a shortcut")]
    public void Other_keys_dont_stop_the_chat_window_getting_ctrl_alt_c(string keys)
    {
        var settings = new AppSettings();
        settings.Hotkeys.MuteMic = keys;
        settings.Hotkeys.Scenes["Just Chatting"] = keys;

        SettingsService.Normalize(settings);

        Assert.Equal("Ctrl+Alt+KeyC", settings.Hotkeys.ChatWindow);
    }

    [Fact]
    public void Ctrl_alt_c_on_a_shortcut_of_a_deleted_scene_still_counts()
    {
        // Normalize can't know which scenes exist, so it plays safe: the chat window gets no shortcut and the Shortcuts
        // page lets her pick one.
        var settings = new AppSettings();
        settings.Hotkeys.Sources["Old scene"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["Old source"] = " Ctrl+Alt+KeyC " };

        SettingsService.Normalize(settings);

        Assert.Null(settings.Hotkeys.ChatWindow);
    }

    [Fact]
    public void Normalizing_twice_changes_nothing()
    {
        var settings = SettingsService.Normalize(new AppSettings());
        settings.Hotkeys.ChatWindow = null;

        SettingsService.Normalize(settings);

        Assert.Null(settings.Hotkeys.ChatWindow);
    }

    [Theory]
    [InlineData(5d, 0.9, 2d, 12d)]
    [InlineData(-1d, 0d, 100d, 32d)]
    [InlineData(0d, 0d, 12d, 12d)]
    [InlineData(0.9, 0.9, 32d, 32d)]
    [InlineData(0.65, 0.65, 20.5, 20.5)]
    public void See_through_and_text_size_stay_within_their_limits(double background, double expectedBackground, double textSize, double expectedTextSize)
    {
        var service = Load($$"""{ "schemaVersion": 1, "chatWindow": { "background": {{Json(background)}}, "textSize": {{Json(textSize)}} } }""");

        Assert.Equal(expectedBackground, service.Current.ChatWindow.Background);
        Assert.Equal(expectedTextSize, service.Current.ChatWindow.TextSize);
    }

    [Fact]
    public void Numbers_that_arent_numbers_get_the_defaults()
    {
        var settings = new AppSettings
        {
            ChatWindow = new ChatWindowSettings
            {
                Background = double.NaN,
                TextSize = double.PositiveInfinity,
                Placement = new WindowPlacement { Left = double.NaN, Top = 0, Width = 380, Height = 520 },
            },
        };

        SettingsService.Normalize(settings);

        Assert.Equal(0.4, settings.ChatWindow.Background);
        Assert.Equal(16, settings.ChatWindow.TextSize);
        Assert.Null(settings.ChatWindow.Placement);
    }

    [Theory]
    [InlineData(1e9, 0d, 380d, 520d)]
    [InlineData(0d, -100001d, 380d, 520d)]
    [InlineData(0d, 0d, 0d, 520d)]
    [InlineData(0d, 0d, 380d, -5d)]
    [InlineData(0d, 0d, 200000d, 520d)]
    [InlineData(0d, 0d, 380d, 100001d)]
    public void A_damaged_spot_is_forgotten(double left, double top, double width, double height)
    {
        var service = Load($$"""{ "schemaVersion": 1, "chatWindow": { "open": true, "placement": { "left": {{Json(left)}}, "top": {{Json(top)}}, "width": {{Json(width)}}, "height": {{Json(height)}} } } }""");

        Assert.Null(service.LoadWarning);
        Assert.Null(service.Current.ChatWindow.Placement);
        Assert.True(service.Current.ChatWindow.Open);
    }

    [Fact]
    public void A_spot_on_the_screen_above_is_kept_and_never_maximized()
    {
        var service = Load("""{ "schemaVersion": 1, "chatWindow": { "placement": { "left": -100, "top": -1800, "width": 570, "height": 780, "maximized": true } } }""");

        var placement = service.Current.ChatWindow.Placement!;
        Assert.Equal((-100d, -1800d, 570d, 780d), (placement.Left, placement.Top, placement.Width, placement.Height));
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void A_missing_chat_window_section_gets_the_defaults()
    {
        var service = Load("""{ "schemaVersion": 1, "chatWindow": null }""");

        Assert.Null(service.LoadWarning);
        Assert.NotNull(service.Current.ChatWindow);
        Assert.False(service.Current.ChatWindow.Open);
        Assert.True(service.Current.ChatWindow.Locked);
        Assert.Equal(0.4, service.Current.ChatWindow.Background);
        Assert.Equal(16, service.Current.ChatWindow.TextSize);
    }

    [Fact]
    public void Everything_about_the_window_survives_a_restart()
    {
        var service = Load(Her080Settings);

        service.Update(s =>
        {
            s.ChatWindow.Open = true;
            s.ChatWindow.Locked = false;
            s.ChatWindow.Background = 0.65;
            s.ChatWindow.TextSize = 22;
            s.ChatWindow.Placement = new WindowPlacement { Left = 100, Top = -1800, Width = 570, Height = 780 };
        });
        var window = Reload().Current.ChatWindow;

        Assert.True(window.Open);
        Assert.False(window.Locked);
        Assert.Equal(0.65, window.Background);
        Assert.Equal(22, window.TextSize);
        Assert.Equal((100d, -1800d, 570d, 780d), (window.Placement!.Left, window.Placement.Top, window.Placement.Width, window.Placement.Height));
    }

    [Fact]
    public void The_chat_window_shortcut_comes_last_so_one_she_already_had_keeps_its_keys()
    {
        var settings = new HotkeySettings { ClearScreen = "Ctrl+Alt+KeyC", GoLive = "F14", ChatWindow = "Ctrl+Alt+KeyC" };

        var bindings = HotkeyBindingMapper.CreateBindings(new StudioState(), settings, chatWindowOpen: true);
        var statuses = HotkeyBindingMapper.MarkDuplicates(bindings);

        var chatWindow = bindings[^1];
        Assert.Equal(HotkeyBindingMapper.ChatWindowId, chatWindow.Id);
        Assert.Equal("Lock/unlock chat window", chatWindow.Name);
        Assert.Equal(new HotkeyIntent(HotkeyIntentKind.ToggleChatWindow), chatWindow.Intent);
        Assert.Equal(HotkeyStatusKind.Registered, statuses.Single(s => s.Binding.Id == "app:clear-screen").Status.Status);
        var clash = statuses.Single(s => s.Binding.Id == HotkeyBindingMapper.ChatWindowId).Status;
        Assert.Equal(HotkeyStatusKind.DuplicateInApp, clash.Status);
        Assert.Equal("app:clear-screen", clash.ConflictingBindingId);
    }

    private static string Json(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    private SettingsService Reload() => new(Paths, NullLogger<SettingsService>.Instance);

    private static string Server(AppSettings settings, string id) => settings.Destinations.Single(d => d.Id == id).ServerUrl;

    private SettingsService Load(string json)
    {
        var paths = Paths;
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, json);
        return new SettingsService(paths, NullLogger<SettingsService>.Instance);
    }
}
