using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using StreamStudio.Core;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.Shortcuts;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.IntegrationTests.Chat;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of the chat window she can put over a game (0.9.0), in the real, built app on the test's
/// hidden desktop (see <see cref="StudioAppTestBase"/>). Chat comes from a stand-in Twitch chat server on
/// 127.0.0.1:19800-19899, never from Twitch, and the app's Ctrl+Alt+C is off, so it can't take those keys from the
/// desktop it runs on. It checks popping the window out from the Studio page and the Chat page; how the window is set
/// up (always on top, never the active window, not in Alt+Tab or on the taskbar, see-through, and clicks going through
/// it while it's locked); that moved onto a screen with other scaling and back, it's resized for each without becoming
/// the active window (when the PC has such a screen); locking and unlocking it with the buttons next to Close, the way
/// that doesn't need its shortcut; the tip about closing Stream Studio; that chat keeps coming over the one connection
/// while the panel is folded and she's on another page; that the connection closes once the window is closed; that
/// messages never reach the log; and that it opens again at start where she left it, locked, moved fully onto the
/// screen, and is still remembered as open after Stream Studio quits.
/// </summary>
public sealed class ChatWindowE2ETests : StudioAppTestBase
{
    private const string Channel = "chatwindow_e2e_channel";
    private const string WindowTitle = "Stream Studio chat";

    /// <summary>Only ever in a chat message, so finding it in a log means a message was logged.</summary>
    private const string MessageOnlyWord = "zebracornflakes";

    /// <summary>A message that looks like markup. It's only ever shown as it is.</summary>
    private const string MarkupMessage = "<Bold>not bold</Bold> {Binding Title} &amp; <LineBreak/>";

    /// <summary>The Studio page's pop-out button, as JSON, or '' when it isn't on the page.</summary>
    private const string PopOutScript = """
        () => {
            const button = document.querySelector('section.chat-panel fluent-button.chat-panel-popout');
            if (!button) return '';
            const box = button.getBoundingClientRect();
            return JSON.stringify({
                label: (button.textContent || '').replace(/\s+/g, ' ').trim(),
                title: button.getAttribute('title') || '',
                shown: box.width > 0 && box.height > 0,
                folded: !!document.querySelector('section.chat-panel.is-collapsed'),
            });
        }
        """;

    private const string ButtonShownScript = """
        ([scope, text]) => {
            const root = scope ? document.querySelector(scope) : document;
            if (!root) return false;
            return [...root.querySelectorAll('fluent-button, button')].some(el => {
                if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== text) return false;
                const box = el.getBoundingClientRect();
                return box.width > 0 && box.height > 0;
            });
        }
        """;

    private const string NoteShownScript = """
        text => [...document.querySelectorAll('section.chat-panel .chat-panel-note > span')].some(el => el.textContent.trim() === text)
        """;

    private const string HideNoteScript = """
        text => {
            for (const note of document.querySelectorAll('section.chat-panel .chat-panel-note')) {
                if ((note.querySelector('span')?.textContent || '').trim() !== text) continue;
                const hide = note.querySelector('button.chat-panel-dismiss[aria-label="Hide this note"]');
                if (!hide) return false;
                hide.click();
                return true;
            }
            return false;
        }
        """;

    private const string RowShownScript = """
        text => [...document.querySelectorAll('section.chat-panel li.chat-message .chat-text')].some(el => el.textContent.replace(/\s+/g, ' ').trim() === text)
        """;

    private const string ToggleScript = """
        () => {
            const toggle = document.querySelector('section.chat-panel button.chat-panel-toggle');
            if (!toggle) return false;
            toggle.click();
            return true;
        }
        """;

    private const string ChannelFieldScript = """
        () => location.pathname === '/chat' && !!document.querySelector('label.field input.ss-input[placeholder="twitch.tv/channel"]')
        """;

    private const string SetChannelScript = """
        value => {
            const input = document.querySelector('label.field input.ss-input[placeholder="twitch.tv/channel"]');
            if (!input) return false;
            input.value = value;
            input.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
        }
        """;

    private const string ShortcutShownScript = """
        name => [...document.querySelectorAll('label.hotkey-label')].some(el => el.textContent.trim() === name)
        """;

    private const string TextShownScript = """
        text => [...document.querySelectorAll('p.ss-muted')].some(el => el.textContent.replace(/\s+/g, ' ').trim() === text)
        """;

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    protected override string RootPrefix => "ss090-chatwindow-e2e-";

    [Fact(Timeout = 600000)]
    public async Task PopsTwitchChatOutIntoAWindowOverTheGame()
    {
        FakeTwitchChatServer? twitch = null;
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the chat window in the real app.", async _ =>
            {
                twitch = await StartTwitchAsync();
                WriteSettings();
                WriteScene();
            }, ct => PopOutAsync(twitch!, ct), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (twitch is not null) await twitch.DisposeAsync();
        }
    }

    [Fact(Timeout = 600000)]
    public async Task OpensAgainWhereSheLeftItWhenItWasOpenAsStreamStudioQuit()
    {
        FakeTwitchChatServer? twitch = null;
        E2ENative.Box main = default;
        var scale = 1.0;
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the chat window in the real app.", async _ =>
            {
                twitch = await StartTwitchAsync();
                main = E2ENative.InScreenPixels(E2ENative.MainScreen);
                scale = E2ENative.MainScreenScale();
                Assert.True(main.Width > 0 && main.Height > 0, "Couldn't read the main screen.");
                WriteSettings(s =>
                {
                    s.ChatWindow.Open = true;
                    s.ChatWindow.Locked = true;
                    s.ChatWindow.Background = 0.6;
                    s.ChatWindow.TextSize = 20;

                    // Mostly past the right edge of the main screen, as after a screen was moved or its scaling changed.
                    s.ChatWindow.Placement = new WindowPlacement { Left = main.Right - 150, Top = main.Top + 200, Width = 380, Height = 520 };
                });
                WriteScene();
            }, ct => OpensAgainAsync(twitch!, main, scale, ct), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (twitch is not null) await twitch.DisposeAsync();
        }
    }

    private async Task PopOutAsync(FakeTwitchChatServer twitch, CancellationToken ct)
    {
        // Twitch chat is set up on the Chat page, which can pop the window out too.
        await NavigateAsync("/chat");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Open chat window” button", ct, new object?[] { null, ChatWindowPresenter.OpenLabel });
        Assert.True(await Page.EvaluateAsync<bool>(SetChannelScript, Channel), "Couldn't type the channel.");
        Assert.Equal(Channel, await twitch.WaitForJoinAsync(TimeSpan.FromSeconds(30)));
        await twitch.SendAsync($":tmi.twitch.tv ROOMSTATE #{Channel}");
        Log("Typed the channel: Stream Studio joined it anonymously.");

        // The Studio page's chat panel pops it out: unlocked, so she can put it where she wants, on the right of the main screen.
        await OpenStudioAsync(ct);
        var popOut = await WaitForPopOutAsync(p => p.Shown && p.Label == ChatWindowPresenter.OpenLabel, "the “Open chat window” button", ct);
        Assert.Equal(ChatWindowPresenter.OpenHint, popOut.Title);
        Assert.Empty(await ChatWindowsAsync());
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { "section.chat-panel", ChatWindowPresenter.OpenLabel, false }), "Couldn't press “Open chat window”.");
        popOut = await WaitForPopOutAsync(p => p.Label == ChatWindowPresenter.CloseLabel, "the button to say “Close chat window”", ct);
        Assert.Equal(string.Empty, popOut.Title);
        var handle = await WaitForChatWindowAsync(TimeSpan.FromSeconds(20), ct);
        var opened = await ReadChatWindowAsync(handle);
        Log($"The chat window opened: {opened}.");
        AssertStyle(opened.ExStyle, locked: false);
        Assert.True(opened.Screen.Contains(opened.Box), $"The chat window ({opened.Box}) should be all on its screen ({opened.Screen}).");
        Assert.Equal(opened.Main, opened.Screen);
        Assert.True(opened.Box.Left > opened.Main.CentreX, $"The chat window ({opened.Box}) should open on the right of the main screen ({opened.Main}).");
        Log($"Unlocked, a click on its middle would go to {opened.AtCentreName} on the hidden desktop.");
        var settings = await WaitForSettingsAsync(s => s.ChatWindow.Open && !s.ChatWindow.Locked, "the chat window to be remembered as open and unlocked", ct);
        Assert.Equal(ChatWindowSettings.DefaultBackground, settings.ChatWindow.Background);
        Assert.Equal(ChatWindowSettings.DefaultTextSize, settings.ChatWindow.TextSize);
        Assert.Equal(1, twitch.Connections);

        // While it's open, the panel locks and unlocks it too: the way that works even when its shortcut can't be used.
        await LockAndUnlockAsync("section.chat-panel", handle, "the panel", ct);

        // Up onto a screen with other scaling and back, as when she drags it to her second screen.
        await MovesAcrossScalingAsync(handle, ct);

        // Her X quits Stream Studio, so the panel says the chat window closes with it. She can hide the tip.
        await WaitForAsync(NoteShownScript, TimeSpan.FromSeconds(10), "the tip about closing Stream Studio", ct, ChatWindowPresenter.QuitTip);
        Assert.True(await Page.EvaluateAsync<bool>(HideNoteScript, ChatWindowPresenter.QuitTip), "Couldn't hide the tip.");
        await WaitForAsync($"text => !(({NoteShownScript})(text))", TimeSpan.FromSeconds(10), "the tip to go", ct, ChatWindowPresenter.QuitTip);
        await WaitForSettingsAsync(s => s.ChatPanel.DismissedNotes.Contains(ChatWindowPresenter.QuitTipId), "the hidden tip to be remembered", ct);
        Log("The panel said the chat window closes with Stream Studio; hid the tip.");

        // Messages, one that looks like markup among them. The panel shows them; the window draws them too.
        await twitch.SendAsync($"@color=#9146FF;display-name=Raider;id=w1 :raider!raider@raider.tmi.twitch.tv PRIVMSG #{Channel} :hello from the raid");
        await twitch.SendAsync($"@display-name=Viewer;id=w2 :viewer!viewer@viewer.tmi.twitch.tv PRIVMSG #{Channel} :{MessageOnlyWord} for everyone");
        await twitch.SendAsync($"@display-name=Tester;id=w3 :tester!tester@tester.tmi.twitch.tv PRIVMSG #{Channel} :{MarkupMessage}");
        await WaitForAsync(RowShownScript, TimeSpan.FromSeconds(20), "the messages in the chat panel", ct, MarkupMessage);

        // Folded away, and on another page: the window keeps chat coming over the same connection, well past the minute
        // chat is kept going for once nothing shows it.
        Assert.True(await Page.EvaluateAsync<bool>(ToggleScript), "Couldn't fold the chat away.");
        await WaitForPopOutAsync(p => p.Folded && p.Shown && p.Label == ChatWindowPresenter.CloseLabel, "the folded panel's “Close chat window” button", ct);
        await NavigateAsync("/settings");
        await WaitForAsync("() => location.pathname === '/settings'", TimeSpan.FromSeconds(20), "the Settings page", ct);
        var watch = Stopwatch.StartNew();
        var sent = 0;
        while (watch.Elapsed < TimeSpan.FromSeconds(75))
        {
            sent++;
            await twitch.SendAsync($"@display-name=Chatter;id=a{sent} :chatter!chatter@chatter.tmi.twitch.tv PRIVMSG #{Channel} :Still here {sent}");
            Assert.Equal(1, twitch.OpenConnections);
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        Assert.Equal(1, twitch.OpenConnections);
        Assert.Equal(1, twitch.Connections);
        Assert.Equal(handle, Assert.Single(await ChatWindowsAsync()));
        Log($"With the panel folded and the Settings page open, chat kept coming for {watch.Elapsed.TotalSeconds:0} s over the one connection ({sent} messages).");

        // The folded panel closes it.
        await OpenStudioAsync(ct);
        await WaitForPopOutAsync(p => p.Folded && p.Shown && p.Label == ChatWindowPresenter.CloseLabel, "the folded panel's “Close chat window” button", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { "section.chat-panel", ChatWindowPresenter.CloseLabel, false }), "Couldn't press “Close chat window”.");
        await WaitForPopOutAsync(p => p.Label == ChatWindowPresenter.OpenLabel, "the button to say “Open chat window” again", ct);
        await WaitForNoChatWindowAsync(ct);
        await WaitForSettingsAsync(s => !s.ChatWindow.Open, "the chat window to be remembered as closed", ct);
        Log("The folded panel closed the chat window.");

        // The Chat page opens it again, in the same spot, and closes it.
        await NavigateAsync("/chat");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Open chat window” button", ct, new object?[] { null, ChatWindowPresenter.OpenLabel });
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { null, ChatWindowPresenter.OpenLabel, false }), "Couldn't press “Open chat window” on the Chat page.");
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Close chat window” button", ct, new object?[] { null, ChatWindowPresenter.CloseLabel });
        handle = await WaitForChatWindowAsync(TimeSpan.FromSeconds(20), ct);
        var again = await ReadChatWindowAsync(handle);
        AssertStyle(again.ExStyle, locked: false);
        Assert.Equal(opened.Box, again.Box);
        await LockAndUnlockAsync(null, handle, "the Chat page", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { null, ChatWindowPresenter.CloseLabel, false }), "Couldn't press “Close chat window” on the Chat page.");
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Open chat window” button again", ct, new object?[] { null, ChatWindowPresenter.OpenLabel });
        await WaitForNoChatWindowAsync(ct);
        Log("The Chat page opened the chat window in the same spot, and closed it.");

        // Nothing shows chat any more: the connection closes after the usual wait.
        await NavigateAsync("/settings");
        await WaitForAsync("() => location.pathname === '/settings'", TimeSpan.FromSeconds(20), "the Settings page", ct);
        watch.Restart();
        await WaitUntilAsync(() => twitch.OpenConnections == 0, TimeSpan.FromSeconds(100), "Stream Studio to stop reading chat once the chat window closed", ct);
        Log($"Stopped reading chat {watch.Elapsed.TotalSeconds:0} s after the chat window closed.");
        Assert.Equal(1, twitch.Connections);

        // Its shortcut is on the Shortcuts page, where she can change or clear it.
        await NavigateAsync("/shortcuts");
        await WaitForAsync(ShortcutShownScript, TimeSpan.FromSeconds(20), "the chat window's shortcut on the Shortcuts page", ct, HotkeyBindingMapper.ChatWindowName);
        Assert.True(await Page.EvaluateAsync<bool>(TextShownScript, ShortcutsPresenter.ChatWindowNote), "The Shortcuts page should say what the chat window's shortcut does.");

        // The log says what the window did, but never what anyone wrote.
        var log = await WaitForLogAsync(text => Regex.Count(text, @"It drew chat \d+ times") >= 2, "the chat window's lines in the log", ct);
        Assert.Equal(2, Regex.Count(log, Regex.Escape("Chat window opened (unlocked).")));
        var draws = Regex.Matches(log, @"It drew chat (\d+) times").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.True(draws[0] >= 2, $"The chat window should have drawn the messages that came while it was open (it drew {draws[0]} times).");
        Assert.DoesNotContain("made the active window", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Couldn't keep Windows from making the chat window active", log, StringComparison.Ordinal);
        Assert.DoesNotContain(MessageOnlyWord, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not bold", log, StringComparison.OrdinalIgnoreCase);
        var capture = log.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Contains("screen captures", StringComparison.Ordinal));
        Log($"The chat window drew chat {string.Join(" and ", draws)} times. On the hidden desktop: {capture ?? "nothing about screen captures in the log"}");
        var refused = log.Split('\n').Select(line => line.Trim()).Where(line => line.Contains("Kept the chat window from becoming the active window", StringComparison.Ordinal)).ToArray();
        Log(refused.Length > 0 ? string.Join(" ", refused) : "Windows never tried to make the chat window the active window.");

        Assert.All(twitch.Received, line => Assert.True(ReadOnly(line), $"A read-only chat connection sent “{line.Split(' ')[0]}”."));
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing.\n" + AppLogTail(15));
        Assert.Empty(PageErrors());
    }

    private async Task OpensAgainAsync(FakeTwitchChatServer twitch, E2ENative.Box main, double scale, CancellationToken ct)
    {
        // It was open when Stream Studio last quit: it opens again at start without her asking, locked as she left it,
        // moved fully onto the screen, and clicks go through it.
        var handle = await WaitForChatWindowAsync(TimeSpan.FromSeconds(60), ct);
        var window = await ReadChatWindowAsync(handle);
        Log($"The chat window opened at start: {window}.");
        AssertStyle(window.ExStyle, locked: true);
        Assert.True(window.Screen.Contains(window.Box), $"The chat window ({window.Box}) should be all on its screen ({window.Screen}).");
        // A big, sharp screen makes the window's smallest size bigger than what she saved, and the window keeps to it.
        var width = Math.Max(380, (int)Math.Ceiling(WindowPlacementMath.ChatWindowMinWidth * scale));
        var height = Math.Max(520, (int)Math.Ceiling(WindowPlacementMath.ChatWindowMinHeight * scale));
        Assert.InRange(window.Box.Width, width - 1, width + 1);
        Assert.InRange(window.Box.Height, height - 1, height + 1);
        if (window.Screen == main)
        {
            Assert.Equal(main.Right, window.Box.Right);
            Assert.Equal(main.Top + 200, window.Box.Top);
        }

        Assert.NotEqual(handle, window.AtCentre);
        Log($"Locked, a click on its middle goes through to {window.AtCentreName}.");
        var settings = ReadSettings();
        Assert.True(settings.ChatWindow.Open);
        Assert.True(settings.ChatWindow.Locked);
        Assert.Equal(0.6, settings.ChatWindow.Background);
        Assert.Equal(20.0, settings.ChatWindow.TextSize);

        // The app knows it's open; with no channel set up, it reads no chat.
        await NavigateAsync("/chat");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Close chat window” button", ct, new object?[] { null, ChatWindowPresenter.CloseLabel });
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the Chat page's “Unlock chat window” button", ct, new object?[] { null, ChatWindowPresenter.UnlockLabel });
        Assert.Equal(0, twitch.Connections);

        // Her X quits Stream Studio: the chat window goes too, and is remembered as open for next time.
        await CloseAppAsync(TimeSpan.FromSeconds(60), ct);
        settings = ReadSettings();
        Assert.True(settings.ChatWindow.Open, "The chat window was open when Stream Studio quit, so it should open again next time.");
        Assert.True(settings.ChatWindow.Locked);
        Assert.Equal(0.6, settings.ChatWindow.Background);
        Assert.Equal(20.0, settings.ChatWindow.TextSize);
        var log = AppLogText();
        Assert.Contains("Chat window opened (locked).", log, StringComparison.Ordinal);
        Assert.Contains("Chat window closed because Stream Studio is quitting.", log, StringComparison.Ordinal);
        Assert.DoesNotContain("made the active window", log, StringComparison.Ordinal);
        Assert.Equal(0, twitch.Connections);
        Assert.Empty(PageErrors());
        Log("Stream Studio quit; the chat window went with it and is remembered as open.");
    }

    private async Task<FakeTwitchChatServer> StartTwitchAsync()
    {
        var twitch = await FakeTwitchChatServer.StartAsync();
        Assert.InRange(twitch.Port, FakeTwitchChatServer.FirstPort, FakeTwitchChatServer.LastPort);
        AppEnvironment[TwitchChatOptions.TestEndpointVariable] = twitch.Uri.ToString();
        Log($"A stand-in Twitch chat server listens on port {twitch.Port}.");
        return twitch;
    }

    private void WriteScene()
    {
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    private static void AssertStyle(long style, bool locked)
    {
        Assert.True((style & E2ENative.WsExTopmost) != 0, "The chat window should stay on top.");
        Assert.True((style & E2ENative.WsExNoActivate) != 0, "The chat window should never take the keyboard from the game.");
        Assert.True((style & E2ENative.WsExToolWindow) != 0, "The chat window should stay out of Alt+Tab and off the taskbar.");
        Assert.True((style & E2ENative.WsExAppWindow) == 0, "The chat window shouldn't be on the taskbar.");
        Assert.True((style & E2ENative.WsExLayered) != 0, "The chat window should be see-through.");
        Assert.True(((style & E2ENative.WsExTransparent) != 0) == locked, locked ? "Clicks should go through the locked chat window." : "The unlocked chat window should take clicks.");
    }

    /// <summary>
    /// Presses “Lock chat window” next to Close (in <paramref name="scope"/>, or anywhere on the page when it's null), then
    /// “Unlock chat window”, and checks that the open, unlocked window locks and unlocks and is remembered each way.
    /// </summary>
    private async Task LockAndUnlockAsync(string? scope, nint handle, string where, CancellationToken ct)
    {
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), $"the “Lock chat window” button on {where}", ct, new object?[] { scope, ChatWindowPresenter.LockLabel });
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { scope, ChatWindowPresenter.LockLabel, false }), $"Couldn't press “Lock chat window” on {where}.");
        await WaitForLockAsync(handle, locked: true, ct);
        await WaitForSettingsAsync(s => s.ChatWindow.Open && s.ChatWindow.Locked, "the chat window to be remembered as locked", ct);

        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), $"the “Unlock chat window” button on {where}", ct, new object?[] { scope, ChatWindowPresenter.UnlockLabel });
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { scope, ChatWindowPresenter.UnlockLabel, false }), $"Couldn't press “Unlock chat window” on {where}.");
        await WaitForLockAsync(handle, locked: false, ct);
        await WaitForSettingsAsync(s => s.ChatWindow.Open && !s.ChatWindow.Locked, "the chat window to be remembered as unlocked", ct);
        Log($"The buttons on {where} locked the chat window and unlocked it again.");
    }

    /// <summary>
    /// Moves the unlocked window onto a screen with other scaling and back, as when she drags it to her second screen:
    /// each time, it's resized for that screen's scaling. That used to make it the active window within Stream Studio;
    /// the log check at the end makes sure it never is. Skipped when every screen has the same scaling, as on the build
    /// machines, and only noted when Windows doesn't change its scaling on the hidden desktop.
    /// </summary>
    private async Task MovesAcrossScalingAsync(nint handle, CancellationToken ct)
    {
        var desktop = Desktop;
        var (screens, start, dpi) = await desktop.RunAsync(() => E2ENative.InScreenPixels(() =>
            (E2ENative.Screens(), E2ENative.WindowBox(handle), E2ENative.ScreenDpiOf(handle))));
        var other = dpi == 0 ? null : screens.FirstOrDefault(s => s.Dpi > 0 && s.Dpi != dpi);
        if (other is null)
        {
            Log($"No screen has other scaling ({string.Join("; ", screens)}), so the chat window wasn't moved between scalings.");
            return;
        }

        // Onto the other screen, keeping its size in pixels: it's resized for that screen's scaling.
        var width = ChatWindowDrag.Rescale(start.Width, dpi, other.Dpi);
        var height = ChatWindowDrag.Rescale(start.Height, dpi, other.Dpi);
        var (there, resized) = await MoveChatWindowAsync(handle, other.Box.Left + 40, other.Box.Top + 40, 0, 0, box => Near(box.Width, width) && Near(box.Height, height), ct);
        if (resized)
        {
            Log($"Moved from {start} at {dpi} dpi onto the screen {other}, the chat window became {there}.");

            // Back where it was: its usual size again.
            var (back, usual) = await MoveChatWindowAsync(handle, start.Left, start.Top, 0, 0, box => Near(box.Width, start.Width) && Near(box.Height, start.Height), ct);
            Assert.True(usual, $"Moved back from the screen {other}, the chat window should be {start.Width}x{start.Height} again, not {back}.\n{AppLogTail(15)}");
            Log($"Moved back, it became {back}.");
        }
        else
        {
            Log($"Moved onto the screen {other}, the chat window stayed {there}: Windows didn't change its scaling on the hidden desktop.");
        }

        // Exactly where it was: nothing she did moved it, so nothing about it is remembered.
        var (exact, same) = await MoveChatWindowAsync(handle, start.Left, start.Top, start.Width, start.Height, box => box == start, ct);
        Assert.True(same, $"The chat window should be back at {start}, not {exact}.\n{AppLogTail(15)}");

        static bool Near(int value, int wanted) => Math.Abs(value - wanted) <= 2;
    }

    /// <summary>
    /// Moves the chat window to (<paramref name="left"/>, <paramref name="top"/>) in screen pixels, and sizes it too
    /// unless <paramref name="width"/> is 0, without activating it; then waits up to 10 s for <paramref name="done"/>.
    /// </summary>
    private async Task<(E2ENative.Box Box, bool Done)> MoveChatWindowAsync(nint handle, int left, int top, int width, int height, Func<E2ENative.Box, bool> done, CancellationToken ct)
    {
        var desktop = Desktop;
        Assert.True(
            await desktop.RunAsync(() => E2ENative.InScreenPixels(() => E2ENative.MoveWindow(handle, left, top, width, height))),
            $"Couldn't move the chat window to ({left},{top}).");
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var box = (await ReadChatWindowAsync(handle)).Box;
            if (done(box)) return (box, true);
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) return (box, false);
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Waits for the chat window to lock (clicks go through it) or unlock, then checks how it's set up.</summary>
    private async Task WaitForLockAsync(nint handle, bool locked, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var window = await ReadChatWindowAsync(handle);
            if (((window.ExStyle & E2ENative.WsExTransparent) != 0) == locked)
            {
                AssertStyle(window.ExStyle, locked);
                return;
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"The chat window didn't {(locked ? "lock" : "unlock")}: {window}.\n{AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>The app's chat windows showing on the hidden desktop (there should never be more than one).</summary>
    private Task<nint[]> ChatWindowsAsync()
    {
        var desktop = Desktop;
        var processId = AppProcessId;
        return desktop.RunAsync(() => desktop.Windows()
            .Where(handle => E2ENative.ProcessIdOf(handle) == processId
                && E2ENative.IsWindowVisible(handle)
                && string.Equals(E2ENative.Title(handle), WindowTitle, StringComparison.Ordinal)
                && E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal))
            .ToArray());
    }

    private async Task<nint> WaitForChatWindowAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var windows = await ChatWindowsAsync();
            Assert.True(windows.Length <= 1, $"{windows.Length} chat windows are showing; there should only ever be one.");
            if (windows.Length == 1) return windows[0];
            if (watch.Elapsed > timeout) throw new TimeoutException($"The chat window didn't show within {timeout.TotalSeconds:0} s.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    private async Task WaitForNoChatWindowAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while ((await ChatWindowsAsync()).Length > 0)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"The chat window didn't close.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>How the chat window is set up and where it is, in screen pixels, and what a click on its middle would reach.</summary>
    private Task<WindowFacts> ReadChatWindowAsync(nint handle)
    {
        var desktop = Desktop;
        return desktop.RunAsync(() => E2ENative.InScreenPixels(() =>
        {
            var box = E2ENative.WindowBox(handle);
            var atCentre = E2ENative.WindowAt(box.CentreX, box.CentreY);
            var name = atCentre == 0 ? "nothing"
                : atCentre == handle ? "the chat window"
                : $"“{E2ENative.Title(atCentre)}” ({E2ENative.ClassName(atCentre)})";
            return new WindowFacts(E2ENative.ExStyle(handle), box, E2ENative.ScreenOf(handle), E2ENative.MainScreen(), atCentre, name);
        }));
    }

    private async Task OpenStudioAsync(CancellationToken ct)
    {
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(90), "the scene to load", ct, "Background");
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Said “Not now” to the overlay offer.");
    }

    private async Task<PopOut> WaitForPopOutAsync(Func<PopOut, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var json = await Page.EvaluateAsync<string>(PopOutScript);
            var popOut = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PopOut>(json, Web);
            if (popOut is not null && done(popOut)) return popOut;
            if (watch.Elapsed > TimeSpan.FromSeconds(20))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The button: {(string.IsNullOrEmpty(json) ? "not on the page" : json)}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    private AppSettings ReadSettings()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<AppSettings>(QuitPathsFixture.ReadShared(Paths.SettingsFile), StudioJson.File)
                    ?? throw new InvalidDataException("settings.json is empty.");
            }
            catch (Exception ex) when (attempt < 30 && ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Stream Studio is saving it right now.
                Thread.Sleep(100);
            }
        }
    }

    private async Task<AppSettings> WaitForSettingsAsync(Func<AppSettings, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var settings = ReadSettings();
            if (done(settings)) return settings;
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"Timed out waiting for {what}.\n{AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Everything in the app's logs.</summary>
    private string AppLogText()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? string.Join('\n', logs.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => QuitPathsFixture.ReadShared(f.FullName)))
            : string.Empty;
    }

    private async Task<string> WaitForLogAsync(Func<string, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var text = AppLogText();
            if (done(text)) return text;
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"Timed out waiting for {what}.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Errors that pages caught, from the app's log (each shows “Something went wrong on this page.”).</summary>
    private string[] PageErrors() => AppLogText().Split('\n')
        .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) && line.Contains("ErrorBoundary", StringComparison.Ordinal))
        .Select(line => line.Trim())
        .ToArray();

    /// <summary>The only things an anonymous, read-only chat connection may send.</summary>
    private static bool ReadOnly(string line) =>
        line == "CAP REQ :twitch.tv/tags twitch.tv/commands"
        || line == "PASS SCHMOOPIIE"
        || Regex.IsMatch(line, "^NICK justinfan[0-9]+$")
        || line == $"JOIN #{Channel}"
        || line == $"PART #{Channel}"
        || line.StartsWith("PONG", StringComparison.Ordinal)
        || line.StartsWith("PING", StringComparison.Ordinal);

    private static async Task WaitUntilAsync(Func<bool> done, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.");
            await Task.Delay(250, ct);
        }
    }

    private sealed record PopOut(string Label, string Title, bool Shown, bool Folded);

    private sealed record WindowFacts(long ExStyle, E2ENative.Box Box, E2ENative.Box Screen, E2ENative.Box Main, nint AtCentre, string AtCentreName)
    {
        public override string ToString() => $"{Box} on a {Screen.Width}x{Screen.Height} screen, extended style 0x{ExStyle:X8}";
    }
}
