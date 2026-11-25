using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Presentation.Alerts;
using StreamStudio.Core.Presentation.Platforms;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.IntegrationTests.Chat;
using StreamStudio.IntegrationTests.Platforms;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of sound alerts (0.12.0), in the real, built app on the test's hidden desktop (see
/// <see cref="StudioAppTestBase"/>). Twitch's API, its EventSub WebSocket and its chat are stand-ins on 127.0.0.1
/// (<see cref="FakeTwitchApiServer"/>, <see cref="FakeTwitchEventSubServer"/>, <see cref="FakeTwitchChatServer"/>) that
/// turn down anything Twitch's docs don't allow, so nothing ever reaches Twitch, and the alert sound is silent, at volume
/// 0, and plays only in the app, where the page's player is stood in for. It checks the Alerts page; a test alert reaching
/// the stream overlay without Twitch; that with only the stream title's permission Stream Studio listens for raids and
/// asks for the rest; approving more while she stays connected; listening on the same connection for every kind she
/// approved; a follow from Twitch playing once (the same message again is skipped); that disconnecting stops listening;
/// and that viewers' names never reach the log and the sign-in never ends up in a file.
/// </summary>
public sealed class AlertsE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test alerts in the real app.";

    /// <summary>The viewer Send test alert uses.</summary>
    private const string TestViewer = "TestViewer";

    /// <summary>Only ever in a follower's name, so finding it in a log means a viewer's name was logged.</summary>
    private const string Follower = "Zebrafollower";

    private const string SoundName = "Follow chime";

    /// <summary>How long the follow alert stays on stream (she can pick 2 to 30 seconds).</summary>
    private const int AlertSeconds = 4;

    private const string MainCard = "section[aria-labelledby='alerts-main-title']";
    private const string NowCard = "section[aria-labelledby='alerts-now-title']";
    private const string FollowCard = "article.alert-card[aria-labelledby='alert-title-follow']";
    private const string NowLine = NowCard + " p[role=status]";
    private const string RecentText = "li.alerts-recent-item .alerts-recent-text";

    private const string TextIsScript = """
        ([selector, text]) => [...document.querySelectorAll(selector)].some(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === text)
        """;

    private const string TextGoneScript = """
        ([selector, text]) => ![...document.querySelectorAll(selector)].some(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === text)
        """;

    private const string CountScript = "selector => document.querySelectorAll(selector).length";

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

    /// <summary>Stands in for the page's player, so nothing is ever heard, and notes the volume of each sound it was asked to play.</summary>
    private const string HookPlayScript = """
        () => {
            window.__ssPlays = [];
            HTMLMediaElement.prototype.play = function () {
                window.__ssPlays.push(this.volume);
                return Promise.resolve();
            };
            return true;
        }
        """;

    private const string PlaysScript = "() => JSON.stringify(window.__ssPlays || [])";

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

    private AlertSettings? _alerts;

    protected override string RootPrefix => "ss0120-alerts-e2e-";

    /// <summary>Each test copy of Stream Studio is closed within 90 seconds of starting: a slower test is ended and fails.</summary>
    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(90);

    [Fact(Timeout = 600000)]
    public async Task SendsATestAlertToTheStream()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchEventSubServer? eventSub = null;
        FakeTwitchChatServer? chat = null;
        var overlayToken = NewOverlayToken();
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                eventSub = await StartEventSubAsync();
                chat = await StartChatAsync();
                WriteSettings();
                WriteScene();
                WriteAlerts(listenWhenNotLive: false);
                await SaveSecretsAsync(overlayToken);
            }, ct => ExplainAsync(api!, () => TestAlertAsync(api!, eventSub!, chat!, overlayToken, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (eventSub is not null) await eventSub.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    [Fact(Timeout = 600000)]
    public async Task ApprovesAlertsOnTwitchAndPlaysAFollow()
    {
        FakeTwitchApiServer? api = null;
        FakeTwitchEventSubServer? eventSub = null;
        FakeTwitchChatServer? chat = null;
        var overlayToken = NewOverlayToken();
        try
        {
            await RunAppAsync(SkipReason, async _ =>
            {
                api = await StartApiAsync();
                eventSub = await StartEventSubAsync();
                chat = await StartChatAsync();
                api.OpenSession = eventSub.IsOpen;
                WriteSettings(s =>
                {
                    s.Twitch.ClientId = FakeTwitchApiServer.ClientId;
                    s.Twitch.UserId = FakeTwitchApiServer.UserId;
                    s.Twitch.Login = FakeTwitchApiServer.Login;
                });
                WriteScene();
                var alerts = WriteAlerts(listenWhenNotLive: true);

                // Connected before 0.12.0, she approved only the stream title's permission; connecting again asks for
                // that and what the alerts she has on need.
                api.AskedScopes = TwitchScopes.Join([TwitchScopes.Broadcast, .. AlertCatalog.ScopesNeeded(alerts)]);
                await SaveSecretsAsync(overlayToken, api.Grant([TwitchScopes.Broadcast]));
            }, ct => ExplainAsync(api!, () => ApproveAsync(api!, eventSub!, chat!, overlayToken, ct)), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (api is not null) await api.DisposeAsync();
            if (eventSub is not null) await eventSub.DisposeAsync();
            if (chat is not null) await chat.DisposeAsync();
        }
    }

    private async Task TestAlertAsync(FakeTwitchApiServer api, FakeTwitchEventSubServer eventSub, FakeTwitchChatServer chat, string overlayToken, CancellationToken ct)
    {
        var alerts = _alerts!;

        // Alerts are on and Twitch isn't connected: the page says to connect it and shows every kind, and nothing goes to Twitch.
        await NavigateAsync("/alerts");
        await WaitForAsync(
            string.Create(CultureInfo.InvariantCulture, $"() => document.querySelectorAll('article.alert-card').length === {AlertCatalog.All.Count}"),
            TimeSpan.FromSeconds(30), "a card for every kind of alert", ct);
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(15), "the line saying to connect Twitch", ct,
            new object?[] { "p.alerts-line", AlertsWords.StatusLine(new AlertsStatus(AlertsListening.NotConnected, [], []), alerts) });
        Assert.True(await Page.EvaluateAsync<bool>(TextIsScript, new object?[] { MainCard + " fluent-button", "Connect Twitch" }), "The Alerts page should offer to connect Twitch.");
        var words = await FoundWordsAsync();
        foreach (var expected in new[] { AlertsWords.DoubleUpNote, AlertsWords.TipsNote, AlertsWords.ListenNote, SoundName })
        {
            Assert.Contains(expected, words, StringComparison.Ordinal);
        }

        Assert.Empty(api.Requests);
        Assert.Empty(eventSub.Sessions);
        Log("Alerts are on and Twitch isn't connected: the page says so and shows every kind, and nothing was sent to Twitch.");
        await ShootAsync("alerts", ct);
        await ShootAsync("alerts-kinds", ct, scrollTo: FollowCard, scrollBlock: "start");

        // The stream overlay, open as OBS has it, and the page's player, stood in for so nothing is heard.
        await using var overlay = await OverlayListener.ConnectAsync(ReadSettings().Overlay.Port, overlayToken, ct);
        Assert.True(await Page.EvaluateAsync<bool>(HookPlayScript), "Couldn't stand in for the page's player.");

        // Send test alert on Follows: it plays now, on stream, in the app's speakers only ("Only me"), and in Recent alerts.
        var text = $"{TestViewer} just followed!";
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(10), "the Follows card's “Send test alert” to press", ct, new object?[] { FollowCard, "Send test alert", false });
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the test alert to play", ct, new object?[] { NowLine, "Playing: " + text });
        var shown = await WaitForMessageAsync(overlay, "alert", m => Text(m, "text") == text, "the popup on the stream overlay", ct);
        Assert.Equal("follow", Text(shown, "kind"));
        Assert.Equal(AlertSeconds * 1000L, (long?)shown["durationMs"]);
        var id = Text(shown, "id");
        Assert.False(string.IsNullOrEmpty(id), "The popup should have an id.");
        await WaitForAsync("() => (window.__ssPlays || []).length >= 1", TimeSpan.FromSeconds(10), "the alert's sound to play in the app", ct);
        Assert.Equal(0.0, Assert.Single(await PlaysAsync()));
        Assert.Empty(overlay.Of("sound"));
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the test alert in Recent alerts", ct, new object?[] { RecentText, text + " (test)" });
        Log("Send test alert played the follow alert: its popup went to the stream overlay, and its sound played only in the app (“Only me”), at volume 0.");
        await ShootAsync("alerts-playing", ct, scrollTo: NowCard, scrollBlock: "start");

        // It leaves the stream when its time is up.
        await WaitForMessageAsync(overlay, "alertEnd", m => Text(m, "id") == id, "the popup to leave the stream overlay", ct, TimeSpan.FromSeconds(AlertSeconds + 10));
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "“Nothing playing right now.”", ct, new object?[] { NowLine, "Nothing playing right now." });
        Assert.Single(overlay.Of("alert"));
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), $"The Alerts page went wrong.\n{AppLogTail(20)}");
        Log("The popup left the stream overlay after its seconds.");

        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        var log = AppLogText();
        Assert.DoesNotContain(TestViewer, log, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(PageErrors());
        Assert.Empty(api.Requests);
        Assert.Empty(eventSub.Sessions);
        Assert.Equal(0, chat.Connections);
        Log("Nothing was sent to Twitch, and the viewer's name never reached the log.");
    }

    private async Task ApproveAsync(FakeTwitchApiServer api, FakeTwitchEventSubServer eventSub, FakeTwitchChatServer chat, string overlayToken, CancellationToken ct)
    {
        var alerts = _alerts!;
        var needed = AlertCatalog.ScopesNeeded(alerts);
        var on = AlertCatalog.All.Where(info => alerts.Rule(info.Kind) is { Enabled: true }).ToArray();
        var free = on.Where(info => info.Scope is null).Select(info => info.EventType).Order(StringComparer.Ordinal).ToArray();
        var all = on.Select(info => info.EventType).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(free);
        Assert.NotEmpty(needed);

        // Connected from before with only the stream title's permission: raids need none, so Stream Studio listens for
        // those right away, and the Alerts page asks her to approve the rest.
        await WaitUntilAsync(() => api.Count("validate") >= 1, TimeSpan.FromSeconds(20), "Stream Studio to check her Twitch sign-in at start", ct);
        await WaitUntilAsync(() => api.Subscriptions.Count >= free.Length, TimeSpan.FromSeconds(20), "Stream Studio to listen for raids", ct);
        var session = Assert.Single(eventSub.Sessions);
        Assert.Equal(string.Empty, session.Query);
        Assert.Equal(free, api.Subscriptions.Select(s => s.Type).Order(StringComparer.Ordinal));
        Assert.All(api.Subscriptions, s => Assert.Equal(session.Id, s.SessionId));

        await NavigateAsync("/alerts");
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(15), "“Listening for alerts on Twitch.”", ct,
            new object?[] { "p.alerts-line", AlertsWords.StatusLine(new AlertsStatus(AlertsListening.Listening, needed, []), alerts) });
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "what she approves when she connects again", ct,
            new object?[] { MainCard + " .ss-warning span", AlertsWords.MissingText(needed) });
        Log($"Connected with only the stream title's permission: Stream Studio listens for {string.Join(", ", free)} and asks her to approve the rest.");
        await ShootAsync("alerts-needs-ok", ct);

        // The Twitch page says so too.
        await NavigateAsync("/twitch");
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(15), "the Twitch page's note that alerts need her OK", ct, new object?[] { ".ss-warning span", ChannelWords.AlertsNeedApproval });

        // She presses Connect Twitch again on the Alerts page: Twitch shows a code, and she stays connected meanwhile.
        await NavigateAsync("/alerts");
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the Alerts page's “Connect Twitch again” to press", ct, new object?[] { MainCard, "Connect Twitch again", false });
        await WaitForAsync(CodeShownScript, TimeSpan.FromSeconds(15), "the code to approve on Twitch", ct, FakeTwitchApiServer.UserCode);
        Assert.True(await Page.EvaluateAsync<bool>(TextIsScript, new object?[] { "p.twitch-line", $"Connected as {FakeTwitchApiServer.Login}" }), "She should stay connected while she approves.");
        Assert.Contains(ChannelWords.ApprovingNote, await FoundWordsAsync(), StringComparison.Ordinal);
        await WaitUntilAsync(() => api.PendingAnswers > 0, TimeSpan.FromSeconds(10), "Stream Studio to ask Twitch whether she has approved the code", ct);
        AssertNothingSecret(await FoundWordsAsync(), "while she approves the code");
        Assert.True(session.IsOpen, "Alerts should keep listening while she approves.");
        Log($"Approving: the Twitch page shows the code while she stays connected, and Twitch has said “not yet” {api.PendingAnswers} time(s).");
        await ShootAsync("twitch-approving", ct);

        // She approves it: Stream Studio keeps the same connection and adds every kind she has on.
        api.Approve();
        await WaitForAsync("() => !document.querySelector('span.twitch-code')", TimeSpan.FromSeconds(15), "the code to go away once she approved it", ct);
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), $"“Connected as {FakeTwitchApiServer.Login}”", ct,
            new object?[] { "p.twitch-line", $"Connected as {FakeTwitchApiServer.Login}" });
        await WaitUntilAsync(() => api.Subscriptions.Count >= all.Length, TimeSpan.FromSeconds(20), "Stream Studio to listen for every kind she approved", ct);
        Assert.Equal(all, api.Subscriptions.Select(s => s.Type).Order(StringComparer.Ordinal));
        Assert.All(api.Subscriptions, s => Assert.Equal(session.Id, s.SessionId));
        Assert.All(api.Subscriptions, s => Assert.Equal(AlertCatalog.ForEvent(s.Type)!.EventVersion, s.Version));
        Assert.Equal(all.Length, api.Count("eventsub"));
        Assert.Single(eventSub.Sessions);
        Assert.Equal(1, api.Count("device"));
        Assert.Equal(1, api.Issued);
        Assert.Equal(0, api.Revoked);
        await WaitForAsync(TextGoneScript, TimeSpan.FromSeconds(10), "the Twitch page to stop asking for her OK", ct, new object?[] { ".ss-warning span", ChannelWords.AlertsNeedApproval });
        AssertNothingSecret(await FoundWordsAsync(), "once she approved");
        Log($"She approved: on the same connection, Stream Studio now listens for all {all.Length} kinds she has on, and her old sign-in wasn't taken back.");

        // A follow comes in from Twitch: it plays once, on stream and in Recent alerts, even when Twitch sends it twice.
        await NavigateAsync("/alerts");
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(15), "“Listening for alerts on Twitch.” with nothing left to approve", ct,
            new object?[] { "p.alerts-line", AlertsWords.StatusLine(new AlertsStatus(AlertsListening.Listening, [], []), alerts) });
        Assert.Equal(0, await Page.EvaluateAsync<int>(CountScript, MainCard + " .ss-warning"));
        await using var overlay = await OverlayListener.ConnectAsync(ReadSettings().Overlay.Port, overlayToken, ct);
        Assert.True(await Page.EvaluateAsync<bool>(HookPlayScript), "Couldn't stand in for the page's player.");
        var follow = new JsonObject
        {
            ["user_id"] = "90017",
            ["user_login"] = Follower.ToLowerInvariant(),
            ["user_name"] = Follower,
            ["broadcaster_user_id"] = FakeTwitchApiServer.UserId,
            ["broadcaster_user_login"] = FakeTwitchApiServer.Login,
            ["broadcaster_user_name"] = FakeTwitchApiServer.Login,
            ["followed_at"] = "2026-11-01T17:00:02.000000000Z",
        };
        var messageId = await session.NotifyAsync("channel.follow", "2", follow);
        var text = $"{Follower} just followed!";
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the follow to play", ct, new object?[] { NowLine, "Playing: " + text });
        var shown = await WaitForMessageAsync(overlay, "alert", m => Text(m, "text") == text, "the follow's popup on the stream overlay", ct);
        Assert.Equal("follow", Text(shown, "kind"));
        await WaitForAsync("() => (window.__ssPlays || []).length >= 1", TimeSpan.FromSeconds(10), "the follow's sound to play in the app", ct);
        Assert.Equal(0.0, Assert.Single(await PlaysAsync()));
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(10), "the follow in Recent alerts", ct, new object?[] { RecentText, text });
        await ShootAsync("alerts-listening", ct, scrollTo: NowCard, scrollBlock: "start");

        await session.NotifyAsync("channel.follow", "2", follow, messageId);
        await Task.Delay(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(1, await Page.EvaluateAsync<int>(CountScript, "li.alerts-recent-item"));
        Assert.Single(overlay.Of("alert"));
        Assert.Single(await PlaysAsync());
        Log("A follow from Twitch played once, on stream and in Recent alerts; the same message sent again was skipped.");

        // She disconnects Twitch: Stream Studio stops listening, and Twitch takes the sign-in back.
        await NavigateAsync("/twitch");
        await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the “Disconnect Twitch” button to press", ct, new object?[] { null, "Disconnect Twitch", false });
        await WaitForAsync(DialogButtonScript, TimeSpan.FromSeconds(10), "the question's “Disconnect” button to press", ct, new object?[] { "Disconnect", true });
        await WaitUntilAsync(() => session.Closed.IsCompleted, TimeSpan.FromSeconds(15), "Stream Studio to stop listening for alerts", ct);
        await WaitUntilAsync(() => api.Revoked == 1, TimeSpan.FromSeconds(10), "Twitch to be asked to take the sign-in back", ct);
        Assert.Single(eventSub.Sessions);
        await NavigateAsync("/alerts");
        await WaitForAsync(TextIsScript, TimeSpan.FromSeconds(15), "the line saying to connect Twitch", ct,
            new object?[] { "p.alerts-line", AlertsWords.StatusLine(new AlertsStatus(AlertsListening.NotConnected, [], []), alerts) });
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), $"The Alerts page went wrong.\n{AppLogTail(20)}");
        Log("Disconnected: Stream Studio stopped listening for alerts, and Twitch took the sign-in back.");

        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        AssertSignInStaysSecret();
        var log = AppLogText();
        Assert.Contains("Twitch connected again, with the permissions she approved.", log, StringComparison.Ordinal);
        Assert.DoesNotContain(Follower, log, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(PageErrors());
        Assert.All(eventSub.Sessions, s => Assert.Equal(0, s.ClientMessages));
        Assert.Equal(0, chat.Connections);
        Log($"The follower's name never reached the log. Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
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
        AppEnvironment[TwitchApiOptions.TestEndpointVariable] = api.Uri.ToString();
        Log($"A stand-in Twitch API listens on port {api.Port}.");
        return api;
    }

    private async Task<FakeTwitchEventSubServer> StartEventSubAsync()
    {
        var eventSub = await FakeTwitchEventSubServer.StartAsync();
        Assert.InRange(eventSub.Port, FakeTwitchApiServer.FirstPort, FakeTwitchApiServer.LastPort);
        AppEnvironment[TwitchEventSubOptions.TestEndpointVariable] = eventSub.Uri.ToString();
        Log($"A stand-in Twitch EventSub server listens on port {eventSub.Port}.");
        return eventSub;
    }

    private async Task<FakeTwitchChatServer> StartChatAsync()
    {
        var chat = await FakeTwitchChatServer.StartAsync();
        AppEnvironment[TwitchChatOptions.TestEndpointVariable] = chat.Uri.ToString();
        Log($"A stand-in Twitch chat server listens on port {chat.Port}.");
        return chat;
    }

    /// <summary>A token for the stream overlay like the ones Stream Studio makes, saved before it starts so the test can open the overlay as OBS does.</summary>
    private static string NewOverlayToken() => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);

    /// <summary>Saves the overlay's token and, when given, a sign-in the stand-in handed out, the way Stream Studio keeps them.</summary>
    private async Task SaveSecretsAsync(string overlayToken, (string Access, string Refresh)? grant = null)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        using var secrets = new SecretStore(Paths, provider.GetRequiredService<ISecretRegistry>(), provider.GetRequiredService<ILogger<SecretStore>>());
        secrets.Set(SecretNames.OverlayToken, overlayToken);
        if (grant is { } signIn)
        {
            secrets.Set(TwitchSecretNames.AccessToken, signIn.Access);
            secrets.Set(TwitchSecretNames.RefreshToken, signIn.Refresh);
        }
    }

    private void WriteScene()
    {
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    /// <summary>
    /// Alerts on, every kind as a new studio file has it, and a silent sound at volume 0 for follows. Sounds play only in
    /// the app ("Only me"), at master volume 0.
    /// </summary>
    private AlertSettings WriteAlerts(bool listenWhenNotLive)
    {
        Directory.CreateDirectory(Paths.MediaDir);
        var state = StudioState.CreateDefault();
        state.SoundsOnStream = false;
        state.MasterVolume = 0;
        var alerts = new AlertSettings
        {
            Enabled = true,
            ListenWhenNotLive = listenWhenNotLive,
            Rules = [.. AlertCatalog.All.Select(info => AlertCatalog.NewRule(info.Kind))],
        };
        var follow = alerts.Rule(AlertKind.Follow)!;
        follow.SoundMediaId = WriteSilentSound();
        follow.SoundName = SoundName;
        follow.Volume = 0;
        follow.Seconds = AlertSeconds;
        state.Alerts = alerts;
        JsonFile.Save(Paths.StudioFile, state);
        _alerts = alerts;
        return alerts;
    }

    /// <summary>Half a second of silence, as a WAV in the app's media folder; returns its media id.</summary>
    private string WriteSilentSound()
    {
        const int rate = 48000, samples = rate / 2;
        var id = MediaIds.New(".wav");
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + samples * 2);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(samples * 2);
            writer.Write(new byte[samples * 2]);
        }

        File.WriteAllBytes(Path.Combine(Paths.MediaDir, id), stream.ToArray());
        return id;
    }

    private Task<string> FoundWordsAsync() => Page.EvaluateAsync<string>(FoundWordsScript);

    private async Task<double[]> PlaysAsync() => JsonSerializer.Deserialize<double[]>(await Page.EvaluateAsync<string>(PlaysScript)) ?? [];

    private static string? Text(JsonObject message, string name) =>
        message[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The page never holds the sign-in, or the device code Stream Studio asks Twitch about.</summary>
    private static void AssertNothingSecret(string words, string when)
    {
        foreach (var (kind, prefix) in Secrets)
        {
            Assert.False(words.Contains(prefix, StringComparison.Ordinal), $"The page held {kind} {when}.");
        }
    }

    /// <summary>
    /// No file Stream Studio left behind (settings, logs, the page's storage, crash notes) holds a sign-in or the device
    /// code, written either way Windows programs write text. Run once Stream Studio has closed.
    /// </summary>
    private void AssertSignInStaysSecret()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(Paths.RoamingRoot))!;
        string[] skipped = [Path.Combine(root, "app"), Paths.ToolsDir];
        var secrets = Secrets
            .SelectMany(s => new[] { (s.Kind, Bytes: Encoding.UTF8.GetBytes(s.Prefix)), (s.Kind, Bytes: Encoding.Unicode.GetBytes(s.Prefix)) })
            .ToArray();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var read = 0;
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
                continue;
            }

            read++;
            foreach (var (kind, pattern) in secrets)
            {
                Assert.False(bytes.AsSpan().IndexOf(pattern) >= 0, $"{Path.GetRelativePath(root, file)} holds {kind} from the sign-in.");
            }
        }

        Assert.True(read > 0, "Found no files to check.");
        Log($"None of the {read} files Stream Studio left behind holds the sign-in.");
    }

    private static bool Under(string path, string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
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

    /// <summary>Everything in the app's logs.</summary>
    private string AppLogText()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? string.Join('\n', logs.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => QuitPathsFixture.ReadShared(f.FullName)))
            : string.Empty;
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

    private static async Task<JsonObject> WaitForMessageAsync(OverlayListener overlay, string type, Func<JsonObject, bool> match, string what, CancellationToken ct, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (overlay.Of(type).FirstOrDefault(match) is { } found) return found;
            if (watch.Elapsed > limit) throw new TimeoutException($"Timed out after {limit.TotalSeconds:0} s waiting for {what}.");
            await Task.Delay(100, ct);
        }
    }

    /// <summary>The stream overlay, open as OBS has it: a WebSocket to Stream Studio's overlay that keeps every message it gets.</summary>
    internal sealed class OverlayListener : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private readonly ConcurrentQueue<JsonObject> _messages = new();
        private readonly CancellationTokenSource _stop = new();
        private Task _reading = Task.CompletedTask;

        public static async Task<OverlayListener> ConnectAsync(int port, string token, CancellationToken ct)
        {
            var listener = new OverlayListener();
            try
            {
                var address = string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{port}/overlay/ws?token={Uri.EscapeDataString(token)}");
                await listener._socket.ConnectAsync(new Uri(address), ct);
            }
            catch
            {
                await listener.DisposeAsync();
                throw;
            }

            listener._reading = Task.Run(listener.ReadAsync, CancellationToken.None);
            return listener;
        }

        /// <summary>The messages of one type it got, in order.</summary>
        public JsonObject[] Of(string type) => [.. _messages.Where(message => Text(message, "type") == type)];

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _reading;
            _socket.Abort();
            _socket.Dispose();
            _stop.Dispose();
        }

        private async Task ReadAsync()
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var result = await _socket.ReceiveAsync(buffer, _stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    if (result.MessageType == WebSocketMessageType.Text && JsonNode.Parse(message.ToArray()) is JsonObject json) _messages.Enqueue(json);
                    message.SetLength(0);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException or ObjectDisposedException)
            {
                // Stream Studio closed, or the test is done listening.
            }
        }
    }
}
