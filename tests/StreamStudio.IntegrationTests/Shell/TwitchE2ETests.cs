using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Presentation.Platforms;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.IntegrationTests.Chat;
using StreamStudio.IntegrationTests.Platforms;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of seeing the viewer count and changing the stream title on Twitch (0.11.0), in the real,
/// built app on the test's hidden desktop (see <see cref="StudioAppTestBase"/>). Twitch's API is a strict stand-in on
/// 127.0.0.1:19700-19799 (<see cref="FakeTwitchApiServer"/>) that turns down any request whose fields or headers don't
/// match Twitch's docs, and chat goes to a stand-in chat server, so nothing ever reaches Twitch. It checks connecting
/// with a code through Stream Studio's own Twitch app with nothing to paste, and through an app of her own whose
/// Client ID she pastes under Advanced; that nothing goes to Twitch before she connects or after
/// she disconnects; reading and changing the title; the viewer count on Go Live, in the menu and in the chat window
/// while she's live, without the chat window ever becoming the active window; and that the sign-in never ends up in a
/// file Stream Studio leaves behind. It never presses the buttons that open her browser.
/// </summary>
public sealed class TwitchE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test the Twitch viewer count and stream title in the real app.";
    private const string Platform = "Twitch";
    private const string NewTitle = "Raiding tonight, come say hi";
    private const int Watching = 37;
    private const int TitleLimit = 140;
    private const string WindowTitle = "Stream Studio chat";
    private const string MainWindowTitle = "Stream Studio";

    /// <summary>Types into a box the way she would, so the page sees it: false when the box isn't there or is turned off.</summary>
    private const string SetValueScript = """
        ([selector, value]) => {
            const box = document.querySelector(selector);
            if (!box || box.disabled) return false;
            box.value = value;
            box.dispatchEvent(new Event('input', { bubbles: true }));
            return true;
        }
        """;

    private const string TextIsScript = """
        ([selector, text]) => [...document.querySelectorAll(selector)].some(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === text)
        """;

    private const string TextHasScript = """
        ([selector, text]) => [...document.querySelectorAll(selector)].some(el => (el.textContent || '').replace(/\s+/g, ' ').includes(text))
        """;

    private const string ValueIsScript = """
        ([selector, value]) => document.querySelector(selector)?.value === value
        """;

    /// <summary>The Twitch page's “Advanced” part, shut the way it starts out.</summary>
    private const string AdvancedClosedScript = """
        () => {
            const advanced = document.querySelector('details.ss-details');
            return !!advanced && !advanced.open;
        }
        """;

    /// <summary>Opens the Twitch page's “Advanced” part the way she would, by pressing its heading: true once it's open.</summary>
    private const string OpenAdvancedScript = """
        () => {
            const advanced = document.querySelector('details.ss-details');
            const heading = advanced?.querySelector('summary');
            if (!advanced || !heading) return false;
            if (!advanced.open) heading.click();
            return advanced.open;
        }
        """;

    /// <summary>
    /// Presses the Twitch page's own “Connect Twitch” button, not the one for an app of her own under Advanced: true once
    /// it's there and can be pressed.
    /// </summary>
    private const string PressConnectScript = """
        () => {
            for (const el of document.querySelectorAll('div.twitch-page fluent-button, div.twitch-page button')) {
                if (el.closest('details')) continue;
                if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== 'Connect Twitch') continue;
                if (el.disabled || el.hasAttribute('disabled')) continue;
                el.click();
                return true;
            }
            return false;
        }
        """;

    /// <summary>The steps for registering an app of her own on Twitch, which end with the box she pastes its Client ID into.</summary>
    private const string OwnAppSteps = "ol.twitch-steps[aria-label=\"Register Stream Studio on Twitch\"]";

    private const string OwnAppBoxScript = $"() => !!document.querySelector('{OwnAppSteps} input.twitch-client-id')";

    /// <summary>The code she approves on Twitch, as the page shows it (spaces and dashes are only there to help her read it).</summary>
    private const string CodeShownScript = """
        code => (document.querySelector('span.twitch-code')?.textContent || '').replace(/[\s-]/g, '') === code
        """;

    /// <summary>
    /// Finds a button with this label in a question the page asks (or anywhere on the page) and presses it when asked
    /// to: true once it's there and can be pressed.
    /// </summary>
    private const string DialogButtonScript = """
        ([text, press]) => {
            const places = [...document.querySelectorAll('fluent-dialog, [role=dialog], [role=alertdialog], dialog'), document];
            for (const place of places) {
                for (const button of place.querySelectorAll('fluent-button, button')) {
                    if ((button.textContent || '').replace(/\s+/g, ' ').trim() !== text) continue;
                    if (button.disabled || button.hasAttribute('disabled')) continue;
                    const box = button.getBoundingClientRect();
                    if (box.width <= 0 || box.height <= 0) continue;
                    if (press) button.click();
                    return true;
                }
            }
            return false;
        }
        """;

    /// <summary>Everything the page holds that someone could read or copy: its text, its markup and what's in its boxes.</summary>
    private const string FoundWordsScript = """
        () => {
            const words = [document.body ? document.body.innerText : '', document.documentElement.outerHTML];
            for (const box of document.querySelectorAll('input, textarea')) {
                if (box.type !== 'password') words.push(box.value || '');
            }
            return words.join('\n');
        }
        """;

    private const string GoLiveReadyScript = "() => !!document.querySelector('fluent-button.go-live-button:not([disabled])')";

    private const string PressGoLiveScript = """
        () => {
            const button = document.querySelector('fluent-button.go-live-button:not([disabled])');
            if (!button) return false;
            button.click();
            return true;
        }
        """;

    // Going live asks first; this presses the question's own "Go live" button (inside the dialog, never the page's).
    private const string PressConfirmGoLiveScript = "() => { for (const d of document.querySelectorAll('fluent-dialog, [role=dialog], [role=alertdialog], dialog')) { for (const b of d.querySelectorAll('fluent-button, button')) { if ((b.textContent || '').trim() === 'Go live' && !b.hasAttribute('disabled')) { b.click(); return true; } } } return false; }";

    private const string StopStreamingShownScript = "() => [...document.querySelectorAll('fluent-button')].some(b => (b.textContent || '').includes('Stop streaming'))";

    private const string LiveQuestionShownScript = "() => !!document.querySelector('.close-choice[data-close-choice=\"live\"]')";

    private const string PressQuitScript = """
        () => {
            const button = document.querySelector('#close-choice-quit');
            if (!button) return false;
            button.click();
            return true;
        }
        """;

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    /// <summary>What must never be on a page or in a file, by what it is (never the value, even in a failure).</summary>
    private static readonly (string Kind, string Prefix)[] Secrets =
    [
        ("an access token", FakeTwitchApiServer.AccessPrefix),
        ("a refresh token", FakeTwitchApiServer.RefreshPrefix),
        ("the device code", FakeTwitchApiServer.DeviceCodePrefix),
    ];

    private static readonly HashSet<string> ProgramFiles = new(StringComparer.OrdinalIgnoreCase) { ".dll", ".exe", ".pdb" };

    protected override string RootPrefix => "ss0110-twitch-e2e-";

    /// <summary>Each test copy of Stream Studio is closed within a minute of starting: a slower test is ended and fails.</summary>
    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(58);

    [Fact(Timeout = 600000)]
    public async Task ConnectsTwitchAndChangesTheTitle()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchChatServer? chat = null;
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                chat = await StartChatAsync();
                WriteSettings();
                WriteScene();
            }, ct => ExplainAsync(api!, () => ConnectAsync(api!, chat!, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    /// <summary>
    /// Connects the other way, as someone who registered an app of her own would: she opens Advanced, pastes its Client
    /// ID and connects; and once she disconnects, Stream Studio's own app is one press away again.
    /// </summary>
    [Fact(Timeout = 600000)]
    public async Task ConnectsThroughAnAppOfHerOwn()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchChatServer? chat = null;
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                chat = await StartChatAsync();
                WriteSettings();
                WriteScene();
            }, ct => ExplainAsync(api!, () => ConnectOwnAppAsync(api!, chat!, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    [Fact(Timeout = 600000)]
    public async Task ShowsTheViewerCountWhileLive()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchChatServer? chat = null;
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                api.StreamListed = true;
                api.Viewers = Watching;
                chat = await StartChatAsync();
                WriteSettings(s =>
                {
                    s.Twitch.ClientId = FakeTwitchApiServer.ClientId;
                    s.Twitch.UserId = FakeTwitchApiServer.UserId;
                    s.Twitch.Login = FakeTwitchApiServer.Login;
                    s.ChatWindow.Open = true;
                    s.ChatWindow.Locked = true;
                });
                await SaveSignInAsync(api.Grant());
                WriteScene();
            }, ct => ExplainAsync(api!, () => WatchAsync(api!, chat!, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    /// <summary>
    /// Goes live with the chat window open and Twitch not connected, to compare what Stream Studio uses while live with
    /// and without the viewer count (it runs against an earlier version's build too, which knows nothing of the API).
    /// </summary>
    [Fact(Timeout = 600000)]
    public async Task GoesLiveWithTheChatWindowOpen()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchChatServer? chat = null;
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                chat = await StartChatAsync();
                WriteSettings(s =>
                {
                    s.ChatWindow.Open = true;
                    s.ChatWindow.Locked = true;
                });
                WriteScene();
            }, ct => ExplainAsync(api!, () => BaselineAsync(api!, chat!, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    private async Task ConnectAsync(FakeTwitchApiServer api, FakeTwitchChatServer chat, CancellationToken ct)
    {
        // Before she connects, Go Live offers to connect Twitch, and nothing at all goes to Twitch.
        await NavigateAsync("/");
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(30), "the “Connect Twitch to see viewers” link on Go Live", ct,
            new object?[] { "a.viewer-connect", ChannelWords.ConnectLink(Platform, ChannelConnection.NotConnected) });
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(10), "the Stream title box's line about connecting Twitch", ct,
            new object?[] { "p.title-connect-line", ChannelWords.TitleConnectLine(Platform, ChannelConnection.NotConnected) });
        Assert.Empty(api.Requests);
        Log("Before she connects, Go Live offers to connect Twitch, and nothing was sent to Twitch.");

        // Stream Studio has a Twitch app of its own, so there's nothing to register: Connect Twitch is there at once, and
        // the steps for an app of her own wait under Advanced.
        await NavigateAsync("/twitch");
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(20), "the note that connecting needs nothing set up first", ct,
            new object?[] { "p.ss-muted", ChannelWords.ConnectNote });
        Assert.True(await Page.EvaluateAsync<bool>(AdvancedClosedScript), "The steps for an app of her own should wait under Advanced.");
        Assert.Contains(ChannelWords.OwnAppSummary, await FoundWordsAsync(), StringComparison.Ordinal);

        // She presses Connect Twitch with no Client ID to paste, and the page shows the code to approve on Twitch.
        await WaitForAsync(PressConnectScript, TimeSpan.FromSeconds(10), "the “Connect Twitch” button to press", ct);
        await WaitForAsync(CodeShownScript, TimeSpan.FromSeconds(15), "the code to approve on Twitch", ct, FakeTwitchApiServer.UserCode);
        await WaitUntilAsync(() => api.PendingAnswers > 0, TimeSpan.FromSeconds(10), "Stream Studio to ask Twitch whether she has approved the code", ct);
        AssertNothingSecret(await FoundWordsAsync(), "while she approves the code");
        Log($"Connecting: the page shows the code to approve, and Twitch has said “not yet” {api.PendingAnswers} time(s).");

        // She approves it on Twitch.
        api.Approve();
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), $"“Connected as {FakeTwitchApiServer.Login}”", ct,
            new object?[] { "p.twitch-line", $"Connected as {FakeTwitchApiServer.Login}" });
        var connected = await WaitForSettingsAsync(s => s.Twitch.UserId == FakeTwitchApiServer.UserId, "her Twitch account to be saved", ct);
        Assert.Equal(TwitchClientId.BuiltIn, connected.Twitch.ClientId);
        Assert.Equal(FakeTwitchApiServer.Login, connected.Twitch.Login);
        Assert.Equal(1, api.Count("device"));
        Assert.Equal(1, api.Issued);
        Assert.True(api.Count("validate") >= 1, "Stream Studio should check the new sign-in with Twitch.");
        AssertNothingSecret(await FoundWordsAsync(), "once she's connected");
        Log("Connected as the stand-in channel.");

        // Go Live shows her title from Twitch, and she changes it.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { null, "Go to Go Live", false }), "Couldn't press “Go to Go Live”.");
        await WaitForAsync(ValueIsScript, TimeSpan.FromSeconds(15), "her title from Twitch in the Stream title box", ct,
            new object?[] { "textarea.title-input", FakeTwitchApiServer.FirstTitle });
        Assert.True(await Page.EvaluateAsync<bool>(SetValueScript, new object?[] { "textarea.title-input", NewTitle }), "Couldn't type the new title.");
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the counter to count the new title", ct,
            new object?[] { "span.title-counter", ChannelWords.TitleCounter(NewTitle, TitleLimit) });
        Assert.Contains(ChannelWords.RightAwayNote(Platform), await FoundWordsAsync(), StringComparison.Ordinal);
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(10), "the “Update title” button to press", ct,
            new object?[] { "section.stream-title-card", "Update title", false });
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), "“Updated on Twitch ✓”", ct,
            new object?[] { "span.title-ok", ChannelWords.TitleResultText(Platform, new TitleResult(NewTitle), TitleLimit) });
        Assert.Equal(NewTitle, Assert.Single(api.TitleUpdates));
        Assert.Equal(NewTitle, api.Title);
        Assert.Equal(1, api.Count("update"));
        Assert.True(api.Count("channels") >= 2, "Stream Studio should read her title, then read it back after changing it.");
        Assert.Equal(0, api.Count("streams"));
        Log("Changed the title: Twitch got only the new title, and Stream Studio read it back.");

        // She disconnects: Twitch is asked to take the sign-in back, it's deleted, and nothing more goes to Twitch.
        await NavigateAsync("/twitch");
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the “Disconnect Twitch” button to press", ct, new object?[] { null, "Disconnect Twitch", false });
        await WaitForAsync(DialogButtonScript, TimeSpan.FromSeconds(10), "the question's “Disconnect” button to press", ct, new object?[] { "Disconnect", true });
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), "the note that she's disconnected", ct,
            new object?[] { "div.ss-note", ChannelWords.DisconnectedText(true) });
        await WaitUntilAsync(() => api.Revoked == 1, TimeSpan.FromSeconds(10), "Twitch to be asked to take the sign-in back", ct);
        Assert.Equal("revoke", api.Requests.Last().Endpoint);
        var asked = api.Requests.Count;
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        Assert.Equal(asked, api.Requests.Count);
        var forgotten = await WaitForSettingsAsync(s => s.Twitch.UserId is null, "her Twitch account to be forgotten", ct);
        Assert.Null(forgotten.Twitch.Login);
        Assert.Equal(TwitchClientId.BuiltIn, forgotten.Twitch.ClientId);

        await NavigateAsync("/");
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), "the “Connect Twitch to see viewers” link again", ct,
            new object?[] { "a.viewer-connect", ChannelWords.ConnectLink(Platform, ChannelConnection.NotConnected) });
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), $"Go Live went wrong.\n{AppLogTail(20)}");
        Assert.Equal(asked, api.Requests.Count);
        Log("Disconnected: the sign-in was taken back and deleted, and nothing more was sent to Twitch.");

        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        AssertSignInStaysSecret();
        var log = AppLogText();
        Assert.Contains("Twitch connected.", log, StringComparison.Ordinal);
        Assert.Contains("Twitch disconnected: the sign-in was deleted from this PC.", log, StringComparison.Ordinal);
        Assert.Equal(0, api.Count("refresh"));
        Assert.Equal(0, chat.Connections);
        Assert.Empty(PageErrors());
        Log($"Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
    }

    private async Task ConnectOwnAppAsync(FakeTwitchApiServer api, FakeTwitchChatServer chat, CancellationToken ct)
    {
        // Under Advanced, the steps say exactly what to fill in on Twitch's developer site.
        await NavigateAsync("/twitch");
        await WaitForAsync(OpenAdvancedScript, TimeSpan.FromSeconds(20), "the Advanced part of the Twitch page to open", ct);
        await WaitForAsync(OwnAppBoxScript, TimeSpan.FromSeconds(10), "the steps to register Stream Studio on Twitch", ct);
        var steps = await FoundWordsAsync();
        foreach (var expected in new[] { ChannelWords.SuggestedAppName(null, null), "http://localhost", "Broadcaster Suite", "Public." })
        {
            Assert.Contains(expected, steps, StringComparison.Ordinal);
        }

        // She pastes her app's Client ID and connects, and the page shows the code to approve on Twitch.
        Assert.True(await Page.EvaluateAsync<bool>(SetValueScript, new object?[] { "input.twitch-client-id", FakeTwitchApiServer.ClientId }), "Couldn't paste the Client ID.");
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(10), "the “Connect Twitch” button under Advanced to press", ct, new object?[] { OwnAppSteps, "Connect Twitch", false });
        await WaitForAsync(CodeShownScript, TimeSpan.FromSeconds(15), "the code to approve on Twitch", ct, FakeTwitchApiServer.UserCode);
        AssertNothingSecret(await FoundWordsAsync(), "while she approves the code");
        api.Approve();
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), $"“Connected as {FakeTwitchApiServer.Login}”", ct,
            new object?[] { "p.twitch-line", $"Connected as {FakeTwitchApiServer.Login}" });
        var own = await WaitForSettingsAsync(s => s.Twitch.UserId == FakeTwitchApiServer.UserId, "her Twitch account to be saved", ct);
        Assert.Equal(FakeTwitchApiServer.ClientId, own.Twitch.ClientId);
        Assert.Equal(1, api.Count("device"));
        Assert.Equal(1, api.Issued);
        Log("Connected through an app of her own.");

        // She disconnects: her app's Client ID stays saved, and Stream Studio's own app is one press away.
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the “Disconnect Twitch” button to press", ct, new object?[] { null, "Disconnect Twitch", false });
        await WaitForAsync(DialogButtonScript, TimeSpan.FromSeconds(10), "the question's “Disconnect” button to press", ct, new object?[] { "Disconnect", true });
        await WaitUntilAsync(() => api.Revoked == 1, TimeSpan.FromSeconds(10), "Twitch to be asked to take the sign-in back", ct);
        var kept = await WaitForSettingsAsync(s => s.Twitch.UserId is null, "her Twitch account to be forgotten", ct);
        Assert.Equal(FakeTwitchApiServer.ClientId, kept.Twitch.ClientId);
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), "the note that her own app's Client ID is saved", ct,
            new object?[] { "p.ss-muted", ChannelWords.OwnAppSaved });
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(10), $"the “{ChannelWords.UseStreamStudioApp}” button to press", ct, new object?[] { null, ChannelWords.UseStreamStudioApp, false });
        await WaitForAsync(CodeShownScript, TimeSpan.FromSeconds(15), "the code to approve on Twitch", ct, FakeTwitchApiServer.UserCode);
        api.Approve();
        await WaitForAsync(TextHasScript, TimeSpan.FromSeconds(15), $"“Connected as {FakeTwitchApiServer.Login}” again", ct,
            new object?[] { "p.twitch-line", $"Connected as {FakeTwitchApiServer.Login}" });
        await WaitForSettingsAsync(s => s.Twitch.UserId == FakeTwitchApiServer.UserId && s.Twitch.ClientId == TwitchClientId.BuiltIn,
            "her Twitch account to be saved with Stream Studio's own app", ct);
        Assert.Equal(2, api.Count("device"));
        Assert.Equal(2, api.Issued);
        Log("Back on Stream Studio's own app.");

        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), $"The Twitch page went wrong.\n{AppLogTail(20)}");
        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        AssertSignInStaysSecret();
        Assert.Equal(0, chat.Connections);
        Assert.Empty(PageErrors());
    }

    private async Task WatchAsync(FakeTwitchApiServer api, FakeTwitchChatServer chat, CancellationToken ct)
    {
        // Connected from before: the sign-in is checked at start, and nothing asks about viewers while she isn't live.
        var handle = await WaitForChatWindowAsync(TimeSpan.FromSeconds(30), ct);
        AssertStyle(await ExStyleAsync(handle), locked: true);
        await WaitUntilAsync(() => api.Count("validate") >= 1, TimeSpan.FromSeconds(10), "Stream Studio to check her Twitch sign-in at start", ct);
        Assert.Equal(0, api.Count("streams"));
        Log("At start, Stream Studio checked her Twitch sign-in and didn't ask about viewers, as she isn't live.");

        await NavigateAsync("/");
        await GoLiveAsync(ct);
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(30), "the viewer count on Go Live", ct,
            new object?[] { ".viewer-line-count > span", ChannelWords.ViewerLine(Platform, ViewerCount.Of(Watching)) });
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the viewer count in the menu", ct,
            new object?[] { "div.nav-viewers > span", ChannelWords.Viewers(Watching) });
        Assert.True(api.Count("streams") >= 1, "Stream Studio should ask Twitch about viewers while she's live.");
        Log("Live: Go Live and the menu show the viewer count from Twitch.");

        // The chat window shows it small in its header, but only while Windows keeps the window out of the stream picture.
        if (AppLogText().Contains("Chat window is left out of screen captures and screenshots.", StringComparison.Ordinal))
        {
            await WaitForLogAsync(text => text.Contains("The chat window shows the viewer count.", StringComparison.Ordinal), "the chat window to show the viewer count", ct);
            Log("The chat window shows the viewer count in its header.");
        }
        else
        {
            Assert.DoesNotContain("The chat window shows the viewer count.", AppLogText(), StringComparison.Ordinal);
            Log("Windows didn't keep the chat window out of screen captures here, so it rightly doesn't show the viewer count.");
        }

        var usage = await MeasureAsync(TimeSpan.FromSeconds(5), ct);
        Log($"Live with Twitch connected and the viewer count showing, over 5 s Stream Studio used {usage}.");
        AssertStyle(await ExStyleAsync(handle), locked: true);
        Assert.DoesNotContain("The chat window was made the active window", AppLogText(), StringComparison.Ordinal);
        LogRunTime();
        await QuitWhileLiveAsync(ct);

        Assert.Equal(0, api.Count("device"));
        Assert.Equal(0, api.Count("refresh"));
        Assert.Equal(0, api.Count("revoke"));
        Assert.Equal(0, chat.Connections);
        AssertSignInStaysSecret();
        Assert.Empty(PageErrors());
        Log($"Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
    }

    private async Task BaselineAsync(FakeTwitchApiServer api, FakeTwitchChatServer chat, CancellationToken ct)
    {
        var handle = await WaitForChatWindowAsync(TimeSpan.FromSeconds(30), ct);
        AssertStyle(await ExStyleAsync(handle), locked: true);
        await NavigateAsync("/");
        await GoLiveAsync(ct);
        var usage = await MeasureAsync(TimeSpan.FromSeconds(5), ct);
        Log($"Live with the chat window open and Twitch not connected, over 5 s Stream Studio used {usage}.");
        AssertStyle(await ExStyleAsync(handle), locked: true);
        LogRunTime();
        await QuitWhileLiveAsync(ct);

        Assert.Empty(api.Requests);
        Assert.Equal(0, chat.Connections);
        Assert.Empty(PageErrors());
        Log($"Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
    }

    /// <summary>Runs a test's steps; when one fails, says what Stream Studio sent Twitch that its docs don't allow, if anything.</summary>
    private static async Task ExplainAsync(FakeTwitchApiServer api, Func<Task> steps)
    {
        try
        {
            await steps();
        }
        catch (Exception ex) when (api.Violations.Count > 0)
        {
            throw new InvalidOperationException($"Stream Studio sent Twitch something its docs don't allow:\n{string.Join('\n', api.Violations)}", ex);
        }

        Assert.Empty(api.Violations);
    }

    private async Task<FakeTwitchApiServer> StartApiAsync()
    {
        var api = await FakeTwitchApiServer.StartAsync();
        Assert.InRange(api.Port, FakeTwitchApiServer.FirstPort, FakeTwitchApiServer.LastPort);
        AppEnvironment[TwitchApiOptions.TestEndpointVariable] = api.Uri.ToString();
        Log($"A stand-in Twitch API listens on port {api.Port}.");
        return api;
    }

    private async Task<FakeTwitchChatServer> StartChatAsync()
    {
        var chat = await FakeTwitchChatServer.StartAsync();
        Assert.InRange(chat.Port, FakeTwitchChatServer.FirstPort, FakeTwitchChatServer.LastPort);
        AppEnvironment[TwitchChatOptions.TestEndpointVariable] = chat.Uri.ToString();
        Log($"A stand-in Twitch chat server listens on port {chat.Port}.");
        return chat;
    }

    /// <summary>Saves a sign-in the stand-in handed out, the way Stream Studio keeps one, as if she had connected before.</summary>
    private async Task SaveSignInAsync((string Access, string Refresh) grant)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        using var secrets = new SecretStore(Paths, provider.GetRequiredService<ISecretRegistry>(), provider.GetRequiredService<ILogger<SecretStore>>());
        secrets.Set(TwitchSecretNames.AccessToken, grant.Access);
        secrets.Set(TwitchSecretNames.RefreshToken, grant.Refresh);
    }

    private void WriteScene()
    {
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    private async Task GoLiveAsync(CancellationToken ct)
    {
        await WaitForAsync(GoLiveReadyScript, TimeSpan.FromSeconds(40), "Go live to be ready", ct);
        var watch = Stopwatch.StartNew();
        Assert.True(await Page.EvaluateAsync<bool>(PressGoLiveScript), "Couldn't press Go live.");
        await WaitForAsync(PressConfirmGoLiveScript, TimeSpan.FromSeconds(30), "the Go live question", ct);
        await WaitForAsync(StopStreamingShownScript, TimeSpan.FromSeconds(30), "the Stop streaming button", ct);
        Log($"Live {watch.ElapsedMilliseconds} ms after pressing Go live.");
    }

    /// <summary>Closes Stream Studio's main window while she's live and answers its question with Quit, which ends the stream.</summary>
    private async Task QuitWhileLiveAsync(CancellationToken ct)
    {
        using var app = Process.GetProcessById(AppProcessId);
        Assert.True(await CloseMainWindowAsync(), "Couldn't find Stream Studio's main window to close.");
        await WaitForAsync(LiveQuestionShownScript, TimeSpan.FromSeconds(15), "the question about quitting while live", ct);
        Assert.True(await Page.EvaluateAsync<bool>(PressQuitScript), "Couldn't press Quit.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await app.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Stream Studio didn't quit within 30 s of pressing Quit.\n{AppLogTail(20)}");
        }

        Log("Quit while live: Stream Studio ended the stream and closed.");
    }

    private Task<bool> CloseMainWindowAsync()
    {
        var desktop = Desktop;
        var processId = AppProcessId;
        return desktop.RunAsync<bool>(() =>
        {
            foreach (var handle in desktop.Windows())
            {
                if (E2ENative.ProcessIdOf(handle) != processId || E2ENative.HasOwner(handle)) continue;
                if (!string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)) continue;
                if (!E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)) continue;
                return E2ENative.PostMessageW(handle, E2ENative.WmClose, 0, 0);
            }

            return false;
        });
    }

    private Task<string> FoundWordsAsync() => Page.EvaluateAsync<string>(FoundWordsScript);

    /// <summary>The page never holds the sign-in, or the device code Stream Studio asks Twitch about.</summary>
    private static void AssertNothingSecret(string words, string when)
    {
        foreach (var (kind, prefix) in Secrets)
        {
            Assert.False(words.Contains(prefix, StringComparison.Ordinal), $"The page held {kind} {when}.");
        }
    }

    /// <summary>
    /// No file Stream Studio left behind (settings, logs, the page's storage, crash notes) holds the sign-in or the
    /// device code, written either way Windows programs write text, and only her settings and the page's own storage
    /// hold the Client ID (hers, or Stream Studio's own that it connects with by default). Run once Stream Studio has
    /// closed, before the test's folder is deleted.
    /// </summary>
    private void AssertSignInStaysSecret()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(Paths.RoamingRoot))!;
        string[] skipped = [Path.Combine(root, "app"), Paths.ToolsDir];
        var secrets = Secrets
            .SelectMany(s => new[] { (s.Kind, Bytes: Encoding.UTF8.GetBytes(s.Prefix)), (s.Kind, Bytes: Encoding.Unicode.GetBytes(s.Prefix)) })
            .ToArray();
        byte[][] clientId =
        [
            Encoding.UTF8.GetBytes(FakeTwitchApiServer.ClientId), Encoding.Unicode.GetBytes(FakeTwitchApiServer.ClientId),
            Encoding.UTF8.GetBytes(TwitchClientId.BuiltIn), Encoding.Unicode.GetBytes(TwitchClientId.BuiltIn),
        ];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var read = 0;
        var locked = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            if (skipped.Any(folder => Under(file, folder)) || ProgramFiles.Contains(Path.GetExtension(file))) continue;
            byte[] bytes;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 16 * 1024 * 1024) continue;
                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                locked++;
                continue;
            }

            read++;
            var name = Path.GetRelativePath(root, file);
            foreach (var (kind, pattern) in secrets)
            {
                Assert.False(Holds(bytes, pattern), $"{name} holds {kind} from the sign-in.");
            }

            if (!Under(file, Paths.WebViewDataDir) && !Path.GetFileName(file).StartsWith("settings.json", StringComparison.OrdinalIgnoreCase))
            {
                Assert.False(clientId.Any(id => Holds(bytes, id)), $"{name} holds the Client ID; only her settings should.");
            }
        }

        Assert.True(read > 0, "Found no files to check.");
        Log($"None of the {read} files Stream Studio left behind holds the sign-in ({locked} couldn't be read).");
    }

    private static bool Holds(ReadOnlySpan<byte> content, ReadOnlySpan<byte> pattern) => content.IndexOf(pattern) >= 0;

    private static bool Under(string path, string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private Task<long> ExStyleAsync(nint handle)
    {
        var desktop = Desktop;
        return desktop.RunAsync<long>(() => E2ENative.ExStyle(handle));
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

    private static async Task WaitUntilAsync(Func<bool> done, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.");
            await Task.Delay(250, ct);
        }
    }

    /// <summary>
    /// How much of one processor core Stream Studio's own process (not its page, the engine or the relay) used over
    /// <paramref name="duration"/>, and its memory at the end.
    /// </summary>
    private async Task<Usage> MeasureAsync(TimeSpan duration, CancellationToken ct)
    {
        using var app = Process.GetProcessById(AppProcessId);
        app.Refresh();
        var before = app.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        await Task.Delay(duration, ct);
        app.Refresh();
        var used = app.TotalProcessorTime - before;
        return new Usage(used.TotalMilliseconds / watch.Elapsed.TotalMilliseconds * 100, app.WorkingSet64, app.PrivateMemorySize64);
    }

    /// <summary>How long the test's copy of Stream Studio has been running (it's ended at <see cref="AppTimeLimit"/>).</summary>
    private void LogRunTime()
    {
        using var app = Process.GetProcessById(AppProcessId);
        Log($"Stream Studio has been running for {(DateTime.Now - app.StartTime).TotalSeconds:0.0} s.");
    }

    private sealed record Usage(double CorePercent, long WorkingSet, long PrivateBytes)
    {
        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"{CorePercent:0.00}% of one processor core ({CorePercent / Environment.ProcessorCount:0.000}% of the whole PC), {WorkingSet / 1048576.0:0} MB of memory ({PrivateBytes / 1048576.0:0} MB its own)");
    }
}
