using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.IntegrationTests.Chat;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of the chat on the Studio page in the real, built app (see <see cref="StudioAppTestBase"/>).
/// Chat comes from a stand-in Twitch chat server on 127.0.0.1:19800-19899, never from Twitch. It checks the notes for
/// sites whose chat can't show (TikTok, YouTube), setting up the channel, messages with the Twitch logo, badges, name
/// colours and filters (and what a screen reader says for each), holding still while she reads (with the keyboard) and
/// the "new messages" button, a moderator's removal, folding the panel away, a small window, the Go Live rows about chat
/// on TikTok, one shared connection, that the connection closes once nothing shows chat, and that no page says
/// "Something went wrong", even when it's left straight away.
/// </summary>
public sealed class ChatPanelE2ETests : StudioAppTestBase
{
    private const string Channel = "studio_e2e_channel";
    private const string TikTokNote = "TikTok comments can't show here, because TikTok doesn't let apps read them yet. You can read them in the TikTok app.";
    private const string YouTubeNote = "YouTube chat doesn't show here yet. You can read it on YouTube.";
    private const string ListLabel = "Chat messages, newest last";
    private const string TurnOn = "Turn on chat overlay";

    /// <summary>Everything the chat panel shows, as JSON, or '' when it isn't on the page.</summary>
    private const string PanelScript = """
        () => {
            const panel = document.querySelector('section.chat-panel');
            if (!panel) return '';
            const text = el => (el?.textContent || '').replace(/\s+/g, ' ').trim();
            // What a screen reader says for a row: the logo's label and the words, without what's hidden from it. The text is
            // joined exactly as it is, so parts with nothing between them come out as one word.
            const read = el => {
                let said = '';
                const walk = node => {
                    if (node.nodeType === Node.TEXT_NODE) { said += node.textContent; return; }
                    if (node.nodeType !== Node.ELEMENT_NODE || node.getAttribute('aria-hidden') === 'true') return;
                    if (node.tagName === 'IMG') { said += node.getAttribute('alt') || ''; return; }
                    node.childNodes.forEach(walk);
                };
                walk(el);
                return said.replace(/\s+/g, ' ').trim();
            };
            const toggle = panel.querySelector('button.chat-panel-toggle');
            return JSON.stringify({
                collapsed: panel.classList.contains('is-collapsed'),
                expanded: toggle?.getAttribute('aria-expanded') || '',
                title: text(toggle),
                chip: text(panel.querySelector('.chat-panel-chip')),
                empty: text(panel.querySelector('.chat-panel-empty-title')),
                notes: [...panel.querySelectorAll('.chat-panel-note > span')].map(text),
                announced: text(panel.querySelector('[role=status][aria-live=polite]')),
                newest: text(panel.querySelector('button.chat-newest')),
                rows: [...panel.querySelectorAll('li.chat-message')].map(li => ({
                    platform: li.dataset.platform || '',
                    logo: li.querySelector('img.chat-platform')?.getAttribute('alt') || '',
                    name: text(li.querySelector('.chat-name')),
                    text: text(li.querySelector('.chat-text')),
                    badges: [...li.querySelectorAll('.chat-badge')].map(text),
                    spoken: [...li.querySelectorAll('.ss-visually-hidden')].map(text),
                    color: li.style.getPropertyValue('--chat-name').trim(),
                    action: li.classList.contains('is-action'),
                    read: read(li),
                    // Whether the row's own styles reach it: they're scoped to the component that draws the row.
                    nameWeight: getComputedStyle(li.querySelector('.chat-name')).fontWeight,
                    textStyle: getComputedStyle(li.querySelector('.chat-text')).fontStyle,
                    badgeDisplays: [...li.querySelectorAll('.chat-badge')].map(b => getComputedStyle(b).display),
                })),
            });
        }
        """;

    /// <summary>Where the panel's message list is scrolled, and whether it has the keyboard focus, as JSON.</summary>
    private const string ListScript = """
        () => {
            const list = document.querySelector('section.chat-panel ol.chat-list');
            if (!list) return '';
            return JSON.stringify({
                top: list.scrollTop,
                height: list.scrollHeight,
                client: list.clientHeight,
                focused: document.activeElement === list,
                tabIndex: list.tabIndex,
                label: list.getAttribute('aria-label') || '',
            });
        }
        """;

    /// <summary>True once every logo in the panel has loaded and shows at 16x16.</summary>
    private const string LogosLoadedScript = """
        async () => {
            const logos = [...document.querySelectorAll('section.chat-panel li.chat-message img.chat-platform')];
            if (logos.length === 0) return false;
            for (const img of logos) {
                try { await img.decode(); } catch { return false; }
                const box = img.getBoundingClientRect();
                if (!img.complete || Math.round(box.width) !== 16 || Math.round(box.height) !== 16) return false;
            }
            return true;
        }
        """;

    private const string FocusListScript = """
        () => {
            const list = document.querySelector('section.chat-panel ol.chat-list');
            if (!list) return false;
            list.focus();
            return document.activeElement === list;
        }
        """;

    private const string ToggleScript = """
        () => {
            const toggle = document.querySelector('section.chat-panel button.chat-panel-toggle');
            if (!toggle) return false;
            toggle.click();
            return true;
        }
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

    private const string ChannelFieldScript = """
        () => location.pathname === '/chat' && !!document.querySelector('label.field input.ss-input[placeholder="twitch.tv/channel"]')
        """;

    private const string ChannelValueScript = """
        () => document.querySelector('label.field input.ss-input[placeholder="twitch.tv/channel"]')?.value || ''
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

    /// <summary>A tick box by its words: 'on', 'off', or '' when it isn't on the page.</summary>
    private const string CheckboxScript = """
        text => {
            for (const label of document.querySelectorAll('label.ss-check')) {
                if ((label.textContent || '').replace(/\s+/g, ' ').trim() !== text) continue;
                const input = label.querySelector('input[type=checkbox]');
                return input ? (input.checked ? 'on' : 'off') : '';
            }
            return '';
        }
        """;

    private const string ClickCheckboxScript = """
        text => {
            for (const label of document.querySelectorAll('label.ss-check')) {
                if ((label.textContent || '').replace(/\s+/g, ' ').trim() !== text) continue;
                const input = label.querySelector('input[type=checkbox]');
                if (!input) return false;
                input.click();
                return true;
            }
            return false;
        }
        """;

    private const string NoteShownScript = """
        text => [...document.querySelectorAll('.ss-note > span, .ss-warning > span')].some(el => el.textContent.trim() === text)
        """;

    private const string CheckRowScript = """
        ([state, text]) => [...document.querySelectorAll('div.check-row.' + state + ' > span')].some(el => el.textContent.trim() === text)
        """;

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    /// <summary>Where the chat panel is next to the picture, and whether anything in it runs off sideways, as JSON.</summary>
    private const string LayoutScript = """
        () => {
            const panel = document.querySelector('section.chat-panel');
            const picture = document.querySelector('.studio-picture');
            const list = panel?.querySelector('ol.chat-list');
            if (!panel || !picture || !list) return '';
            const a = panel.getBoundingClientRect(), b = picture.getBoundingClientRect();
            return JSON.stringify({
                overlaps: a.left < b.right - 0.5 && b.left < a.right - 0.5 && a.top < b.bottom - 0.5 && b.top < a.bottom - 0.5,
                below: a.top >= b.bottom - 0.5,
                right: a.right,
                viewport: document.documentElement.clientWidth,
                panelSideways: panel.scrollWidth - panel.clientWidth,
                listSideways: list.scrollWidth - list.clientWidth,
            });
        }
        """;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    protected override string RootPrefix => "ss060-chat-e2e-";

    [Fact(Timeout = 600000)]
    public async Task ShowsTwitchChatOnTheStudioPageWithItsLogo()
    {
        FakeTwitchChatServer? twitch = null;
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the chat on the Studio page in the real app.", async _ =>
            {
                twitch = await FakeTwitchChatServer.StartAsync();
                Assert.InRange(twitch.Port, FakeTwitchChatServer.FirstPort, FakeTwitchChatServer.LastPort);
                AppEnvironment[TwitchChatOptions.TestEndpointVariable] = twitch.Uri.ToString();
                Log($"A stand-in Twitch chat server listens on port {twitch.Port}.");
                WriteSettings(s =>
                {
                    foreach (var id in new[] { DestinationSettings.TikTokId, DestinationSettings.YouTubeId })
                    {
                        var destination = s.Destinations.Single(d => d.Id == id);
                        destination.Enabled = true;
                        destination.ServerUrl = $"rtmp://127.0.0.1:{NextPort()}/app";
                    }

                    Assert.Equal(DestinationMode.Vertical, s.Destinations.Single(d => d.Id == DestinationSettings.TikTokId).Mode);
                });
                Directory.CreateDirectory(Paths.EngineDir);
                File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
                File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
            }, ct => ChatOnTheStudioPageAsync(twitch!, ct), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (twitch is not null) await twitch.DisposeAsync();
        }
    }

    private async Task ChatOnTheStudioPageAsync(FakeTwitchChatServer twitch, CancellationToken ct)
    {
        // Before chat is set up: a note for each site she streams to whose chat can't show, and no connection.
        await OpenStudioAsync(ct);
        var panel = await WaitForPanelAsync(p => p.Chip.Length > 0 && p.Empty.Length > 0, "the chat panel", ct);
        Assert.False(panel.Collapsed);
        Assert.Equal("true", panel.Expanded);
        Assert.Equal("Chat", panel.Title);
        Assert.Equal("Twitch chat: not set up", panel.Chip);
        Assert.Equal("Chat isn't set up yet", panel.Empty);
        Assert.Equal([TikTokNote, YouTubeNote], panel.Notes);
        Assert.Empty(panel.Rows);
        Assert.Equal(0, twitch.Connections);

        Assert.True(await Page.EvaluateAsync<bool>(HideNoteScript, YouTubeNote), "Couldn't hide the YouTube note.");
        await WaitForPanelAsync(p => p.Notes.SequenceEqual([TikTokNote]), "the YouTube note to go", ct);
        Log("The panel says chat isn't set up, with notes for TikTok and YouTube; hid the YouTube one.");

        // "Set up chat" goes to the Chat overlay page, where the channel name goes.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { "section.chat-panel", "Set up chat", false }), "Couldn't press “Set up chat”.");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        await WaitForAsync(NoteShownScript, TimeSpan.FromSeconds(10), "why Twitch chat stays off TikTok", ct, ChatOnStream.TikTokReason);
        Assert.Equal("off", await Page.EvaluateAsync<string>(CheckboxScript, "Also show on TikTok"));
        Assert.Equal("off", await Page.EvaluateAsync<string>(CheckboxScript, TurnOn));
        Assert.True(await Page.EvaluateAsync<bool>(SetChannelScript, Channel), "Couldn't type the channel.");
        Assert.Equal(Channel, await twitch.WaitForJoinAsync(TimeSpan.FromSeconds(30)));
        await twitch.SendAsync($":tmi.twitch.tv ROOMSTATE #{Channel}");
        var signIn = twitch.Received;
        Assert.Contains("PASS SCHMOOPIIE", signIn);
        Assert.Contains(signIn, line => Regex.IsMatch(line, "^NICK justinfan[0-9]+$"));
        Log("Typed the channel: Stream Studio joined it anonymously.");

        // Connected, on the Studio page: one connection for the Chat page and the panel.
        await OpenStudioAsync(ct);
        panel = await WaitForPanelAsync(p => p.Chip == "Twitch chat: connected" && p.Empty == "No messages yet", "the panel to say Twitch chat is connected", ct);
        Assert.Equal([TikTokNote], panel.Notes);
        Assert.Equal(1, twitch.Connections);

        await twitch.SendAsync($"@badges=moderator/1;color=#22C55E;display-name=HelpfulMod;id=m1 :helpfulmod!helpfulmod@helpfulmod.tmi.twitch.tv PRIVMSG #{Channel} :Welcome in, everyone!");
        await twitch.SendAsync($"@display-name=Viewer;id=m2 :viewer!viewer@viewer.tmi.twitch.tv PRIVMSG #{Channel} :first");
        await twitch.SendAsync($"@display-name=Viewer2;id=m3 :viewer2!viewer2@viewer2.tmi.twitch.tv PRIVMSG #{Channel} :!discord");
        await twitch.SendAsync($"@display-name=Nightbot;id=m4 :nightbot!nightbot@nightbot.tmi.twitch.tv PRIVMSG #{Channel} :Remember to follow!");
        await twitch.SendAsync($"@display-name=Waver;id=m5 :waver!waver@waver.tmi.twitch.tv PRIVMSG #{Channel} :\u0001ACTION waves hello\u0001");
        await twitch.SendAsync($"@display-name=Viewer;id=m6 :viewer!viewer@viewer.tmi.twitch.tv PRIVMSG #{Channel} :that was fun");
        panel = await WaitForPanelAsync(p => p.Rows.Any(r => r.Text == "that was fun"), "the messages", ct);
        Assert.Equal(["Welcome in, everyone!", "first", "waves hello", "that was fun"], panel.Rows.Select(r => r.Text));
        Assert.All(panel.Rows, row =>
        {
            Assert.Equal("twitch", row.Platform);
            Assert.Equal("Twitch", row.Logo);
        });
        var mod = panel.Rows[0];
        Assert.Equal("HelpfulMod", mod.Name);
        Assert.Equal(["MOD"], mod.Badges);
        Assert.Equal(["moderator"], mod.Spoken);
        Assert.Equal("#22C55E", mod.Color, ignoreCase: true);
        Assert.True(panel.Rows[2].Action);
        Assert.Equal("Waver", panel.Rows[2].Name);
        Assert.Equal("Twitch moderator HelpfulMod Welcome in, everyone!", mod.Read);
        Assert.Equal("Twitch Viewer first", panel.Rows[1].Read);
        Assert.Equal("Twitch Waver waves hello", panel.Rows[2].Read);
        Assert.All(panel.Rows, row => Assert.Equal("700", row.NameWeight));
        Assert.Equal(["inline-block"], mod.BadgeDisplays);
        Assert.Equal("normal", mod.TextStyle);
        Assert.Equal("italic", panel.Rows[2].TextStyle);
        Assert.True(panel.Announced is "" or "Twitch chat: connected", "Only changes to the connection are read out, never messages.");
        await WaitForAsync(LogosLoadedScript, TimeSpan.FromSeconds(10), "the Twitch logos to load", ct);
        var list = await ReadListAsync();
        Assert.Equal(0, list.TabIndex);
        Assert.Equal(ListLabel, list.Label);
        Log("Messages show with the Twitch logo, the moderator badge and name colour; the command and the bot are hidden.");

        // Enough to scroll: it follows the newest message.
        for (var i = 1; i <= 40; i++)
        {
            await twitch.SendAsync($"@display-name=Chatter;id=b{i} :chatter!chatter@chatter.tmi.twitch.tv PRIVMSG #{Channel} :Message {i}");
        }

        await WaitForPanelAsync(p => p.Rows.Length > 0 && p.Rows[^1].Text == "Message 40", "40 more messages", ct);
        await WaitForListAsync(l => l.Height > l.Client + 50 && l.FromBottom <= 24, "the list to follow the newest message", ct);

        var emulation = await EmulateAsync(1280, 800, ct);
        try
        {
            // She goes back to the oldest message with the keyboard, and the list holds still while she reads.
            Assert.True(await Page.EvaluateAsync<bool>(FocusListScript), "Couldn't put the keyboard focus on the chat list.");
            await Page.Keyboard.PressAsync("Home");
            await WaitForListAsync(l => l.Top <= 1 && l.Focused, "Home to show the oldest message", ct);
            await Task.Delay(1000, ct);
            for (var i = 1; i <= 3; i++)
            {
                await twitch.SendAsync($"@display-name=Chatter;id=c{i} :chatter!chatter@chatter.tmi.twitch.tv PRIVMSG #{Channel} :Later {i}");
            }

            panel = await WaitForPanelAsync(p => p.Newest.StartsWith("3 new messages", StringComparison.Ordinal), "the “3 new messages” button", ct);
            Assert.DoesNotContain(panel.Rows, r => r.Text.StartsWith("Later", StringComparison.Ordinal));
            Assert.Equal("Message 40", panel.Rows[^1].Text);
            Assert.True((await ReadListAsync()).Top <= 1, "The list should hold still while she reads.");

            // A moderator removes a message she's reading: it goes at once, and the list still holds still.
            await twitch.SendAsync($"@login=viewer;target-msg-id=m2 :tmi.twitch.tv CLEARMSG #{Channel} :first");
            panel = await WaitForPanelAsync(p => !p.Rows.Any(r => r.Text == "first"), "the removed message to go", ct);
            Assert.StartsWith("3 new messages", panel.Newest, StringComparison.Ordinal);
            Assert.Equal(["Welcome in, everyone!", "waves hello", "that was fun", "Message 1"], panel.Rows.Take(4).Select(r => r.Text));
            Assert.DoesNotContain(panel.Rows, r => r.Text.StartsWith("Later", StringComparison.Ordinal));

            // Tab to the button and press Enter: the newest messages show and the focus goes back to the list.
            await Page.Keyboard.PressAsync("Tab");
            await WaitForAsync("() => document.activeElement?.matches('section.chat-panel button.chat-newest') === true", TimeSpan.FromSeconds(5), "the “new messages” button to have the focus", ct);
            await Page.Keyboard.PressAsync("Enter");
            await WaitForPanelAsync(p => p.Newest.Length == 0 && p.Rows.Length > 0 && p.Rows[^1].Text == "Later 3", "the newest messages", ct);
            await WaitForListAsync(l => l.FromBottom <= 24 && l.Focused, "the list to show the newest message and keep the focus", ct);
            Log("Home held the list still with “3 new messages”; a removed message went at once; Tab and Enter went back to the newest.");
        }
        finally
        {
            await StopEmulatingAsync(emulation);
        }

        // Folded away, the title counts new messages; opened again, they're there. Still one connection.
        Assert.True(await Page.EvaluateAsync<bool>(ToggleScript), "Couldn't fold the chat away.");
        panel = await WaitForPanelAsync(p => p.Collapsed && p.Expanded == "false" && p.Title == "Chat", "the chat to fold away", ct);
        Assert.Empty(panel.Rows);
        Assert.Equal(string.Empty, panel.Chip);
        await twitch.SendAsync($"@display-name=Chatter;id=f1 :chatter!chatter@chatter.tmi.twitch.tv PRIVMSG #{Channel} :Folded 1");
        await twitch.SendAsync($"@display-name=Chatter;id=f2 :chatter!chatter@chatter.tmi.twitch.tv PRIVMSG #{Channel} :Folded 2");
        await WaitForPanelAsync(p => p.Title == "Chat · 2 new", "the folded title to count 2 new messages", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ToggleScript), "Couldn't open the chat again.");
        await WaitForPanelAsync(p => !p.Collapsed && p.Expanded == "true" && p.Rows.Length > 0 && p.Rows[^1].Text == "Folded 2", "the chat to open on the newest messages", ct);
        Assert.Equal(1, twitch.Connections);
        Assert.Equal(1, twitch.OpenConnections);
        Log("Folded, the title said “Chat · 2 new”; opened again on the newest messages.");

        await Page.EvaluateAsync("() => document.activeElement?.blur()");
        const string Settled = "() => !!document.querySelector('canvas.live-picture-canvas.has-frame')";
        await WaitQuietlyAsync(Settled, TimeSpan.FromSeconds(60), "the live picture", ct);
        await ShootAsync("14-chat-panel", ct, scrollTo: "section.chat-panel", settle: Settled);

        // Beside the picture in a big window, under it in a small one: never on top of it, and nothing runs off sideways.
        foreach (var (width, height, below) in new[] { (1280, 800, false), (944, 600, true) })
        {
            var session = await EmulateAsync(width, height, ct);
            try
            {
                var layout = JsonSerializer.Deserialize<Layout>(await Page.EvaluateAsync<string>(LayoutScript), Web) ?? throw new InvalidOperationException("The chat panel or the picture isn't on the page.");
                Assert.False(layout.Overlaps, $"At {width}x{height} the chat panel covers the picture.");
                Assert.Equal(below, layout.Below);
                Assert.True(layout.Right <= layout.Viewport + 0.5, $"At {width}x{height} the chat panel runs off the right edge.");
                Assert.True(layout.PanelSideways <= 1 && layout.ListSideways <= 1, $"At {width}x{height} the chat panel scrolls sideways.");
            }
            finally
            {
                await StopEmulatingAsync(session);
            }
        }

        // Chat on stream: Go Live says it stays off the TikTok picture, and which sites get it with the Twitch picture.
        await NavigateAsync("/chat");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        Assert.Equal(Channel, await Page.EvaluateAsync<string>(ChannelValueScript));
        await SetCheckboxAsync(TurnOn, true, ct);
        await NavigateAsync("/");
        await WaitForAsync(CheckRowScript, TimeSpan.FromSeconds(20), "Go Live's row about chat on TikTok", ct, new object[] { "ok", "Twitch chat stays off your TikTok picture." });
        await WaitForAsync(CheckRowScript, TimeSpan.FromSeconds(20), "Go Live's row about YouTube", ct, new object[] { "info", "YouTube gets your Twitch picture, so Twitch chat on it shows there too." });
        Log("Go Live says Twitch chat stays off the TikTok picture, and that YouTube gets the Twitch picture with its chat.");

        await OpenStudioAsync(ct);
        panel = await WaitForPanelAsync(p => p.Chip == "Twitch chat: connected" && p.Rows.Length > 0, "the chat panel again", ct);
        Assert.Equal([TikTokNote], panel.Notes);
        Assert.Equal(1, twitch.Connections);

        // Nothing shows chat any more: the connection closes after a short wait.
        await NavigateAsync("/chat");
        await WaitForAsync(ChannelFieldScript, TimeSpan.FromSeconds(20), "the Chat overlay page", ct);
        await SetCheckboxAsync(TurnOn, false, ct);
        await NavigateAsync("/settings");
        await WaitForAsync("() => location.pathname === '/settings'", TimeSpan.FromSeconds(20), "the Settings page", ct);
        var watch = Stopwatch.StartNew();
        await WaitUntilAsync(() => twitch.OpenConnections == 0, TimeSpan.FromSeconds(100), "Stream Studio to stop reading chat once nothing shows it", ct);
        Log($"Stopped reading chat {watch.Elapsed.TotalSeconds:0} s after nothing showed it.");
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(30), "Chat should keep going for a little while, so a quick look at another page doesn't reconnect.");

        Assert.Equal(1, twitch.Connections);
        var sent = twitch.Received;
        Assert.DoesNotContain(sent, line => line.StartsWith("PRIVMSG", StringComparison.Ordinal));
        Assert.All(sent, line => Assert.True(ReadOnly(line), $"A read-only chat connection sent “{line.Split(' ')[0]}”."));

        // Quick page changes (leaving Go Live as the app opens, turning the chat box off and leaving at once) never break a page.
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing.\n" + AppLogTail(15));
        Assert.Empty(PageErrors());
        Log("No page said “Something went wrong”, even when left straight away.");
    }

    /// <summary>Errors that pages caught, from the app's log (each shows “Something went wrong on this page.”).</summary>
    private string[] PageErrors()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? logs.GetFiles().SelectMany(f => QuitPathsFixture.ReadShared(f.FullName).Split('\n'))
                .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) && line.Contains("ErrorBoundary", StringComparison.Ordinal))
                .Select(line => line.Trim())
                .ToArray()
            : [];
    }

    /// <summary>The only things an anonymous, read-only chat connection may send.</summary>
    private static bool ReadOnly(string line) =>
        line == "CAP REQ :twitch.tv/tags twitch.tv/commands"
        || line == "PASS SCHMOOPIIE"
        || Regex.IsMatch(line, "^NICK justinfan[0-9]+$")
        || line == $"JOIN #{Channel}"
        || line == $"PART #{Channel}"
        || line.StartsWith("PONG", StringComparison.Ordinal)
        || line.StartsWith("PING", StringComparison.Ordinal);

    private async Task OpenStudioAsync(CancellationToken ct)
    {
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(90), "the scene to load", ct, "Background");
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Said “Not now” to the overlay offer.");
    }

    private async Task SetCheckboxAsync(string text, bool on, CancellationToken ct)
    {
        var want = on ? "on" : "off";
        if (await Page.EvaluateAsync<string>(CheckboxScript, text) != want)
        {
            Assert.True(await Page.EvaluateAsync<bool>(ClickCheckboxScript, text), $"Couldn't find “{text}”.");
        }

        await WaitForAsync($"text => (({CheckboxScript})(text)) === '{want}'", TimeSpan.FromSeconds(10), $"“{text}” to be {want}", ct, text);
    }

    private async Task<PanelView?> ReadPanelAsync()
    {
        var json = await Page.EvaluateAsync<string>(PanelScript);
        return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PanelView>(json, Web);
    }

    private async Task<ListState> ReadListAsync()
    {
        var json = await Page.EvaluateAsync<string>(ListScript);
        return string.IsNullOrEmpty(json) ? throw new InvalidOperationException("The chat list isn't on the page.") : JsonSerializer.Deserialize<ListState>(json, Web)!;
    }

    private async Task<PanelView> WaitForPanelAsync(Func<PanelView, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var panel = await ReadPanelAsync();
            if (panel is not null && done(panel)) return panel;
            if (watch.Elapsed > TimeSpan.FromSeconds(20))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The panel: {(panel is null ? "not on the page" : JsonSerializer.Serialize(panel, Web))}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    private async Task<ListState> WaitForListAsync(Func<ListState, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var json = await Page.EvaluateAsync<string>(ListScript);
            var list = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ListState>(json, Web);
            if (list is not null && done(list)) return list;
            if (watch.Elapsed > TimeSpan.FromSeconds(15))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The list: {json}");
            }

            await Task.Delay(100, ct);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> done, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.");
            await Task.Delay(250, ct);
        }
    }

    /// <summary>The engine's scene: one scene with a coloured background.</summary>
    internal static JsonObject Collection() => new()
    {
        ["name"] = "Stream Studio",
        ["current_scene"] = "Just chatting",
        ["current_program_scene"] = "Just chatting",
        ["current_transition"] = "Fade",
        ["transition_duration"] = 300,
        ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Just chatting" }),
        ["groups"] = new JsonArray(),
        ["sources"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "color_source",
                ["versioned_id"] = "color_source_v3",
                ["name"] = "Background",
                ["enabled"] = true,
                ["settings"] = new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 },
            },
            new JsonObject
            {
                ["id"] = "scene",
                ["versioned_id"] = "scene",
                ["name"] = "Just chatting",
                ["enabled"] = true,
                ["settings"] = new JsonObject
                {
                    ["id_counter"] = 1,
                    ["custom_size"] = false,
                    ["items"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "Background",
                        ["id"] = 1,
                        ["visible"] = true,
                        ["locked"] = true,
                        ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                        ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
                        ["rot"] = 0.0,
                        ["align"] = 5,
                        ["bounds_type"] = 0,
                        ["bounds_align"] = 0,
                        ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                    }),
                },
            }),
    };

    private sealed record PanelView(bool Collapsed, string Expanded, string Title, string Chip, string Empty, string[] Notes, string Announced, string Newest, MessageRow[] Rows);

    private sealed record MessageRow(string Platform, string Logo, string Name, string Text, string[] Badges, string[] Spoken, string Color, bool Action, string Read, string NameWeight, string TextStyle, string[] BadgeDisplays);

    private sealed record ListState(double Top, double Height, double Client, bool Focused, int TabIndex, string Label)
    {
        public double FromBottom => Height - Client - Top;
    }

    private sealed record Layout(bool Overlaps, bool Below, double Right, double Viewport, double PanelSideways, double ListSideways);
}
