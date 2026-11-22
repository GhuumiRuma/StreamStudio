using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using StreamStudio.Core;
using StreamStudio.Core.Presentation.Widgets;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Text &amp; banners and the Scenes list in the real app (opt-in), with three scenes in the engine: texts that belong to
/// one scene or several, the social media bar and its accounts, the live scene deciding what shows, and selecting a
/// scene on the Studio page before showing or deleting it. Pictures go to STREAMSTUDIO_SHOTS_DIR.
/// </summary>
public sealed class TextBannersE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test Text & banners and the Scenes list in the real app.";
    private const string AllScenes = "All scenes";
    private const string Chatting = "Just chatting";
    private const string Gaming = "Gaming";
    private const string BeRightBack = "Be right back";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private const string Prelude = """
        const clean = s => (s || '').replace(/\s+/g, ' ').trim();
        const own = el => clean([...el.childNodes].filter(n => n.nodeType === 3).map(n => n.textContent).join(' '));
        const cardOf = name => [...document.querySelectorAll('article.widget-card')].find(c => c.querySelector('input.title-input')?.value === name);
        const tileOf = name => [...document.querySelectorAll('ul.scene-grid > li.scene-tile')].find(li => clean(li.querySelector('.scene-tile-name')?.textContent) === name);
        const sceneChips = () => [...document.querySelectorAll('section.scene-bar .scene-chips > button.scene-chip')];
        """;

    /// <summary>The scene buttons, their note and the buttons that add a text, as the page shows them.</summary>
    private static readonly string BarScript = Script("", """
        const bar = document.querySelector('section.scene-bar');
        if (!bar) return '';
        return JSON.stringify({
            chips: sceneChips().map(b => ({ name: own(b), active: b.getAttribute('aria-pressed') === 'true', live: !!b.querySelector('.scene-live') })),
            note: clean(bar.querySelector('.scene-note')?.textContent),
            addLabel: clean(bar.querySelector('.scene-add-label')?.textContent),
            presets: [...bar.querySelectorAll('.scene-add fluent-button')].map(b => clean(b.textContent)),
        });
        """);

    private static readonly string PickSceneScript = Script("label", """
        const chip = sceneChips().find(b => own(b) === label);
        if (!chip) return false;
        chip.click();
        return true;
        """);

    private static readonly string PickedScript = Script("label", "return sceneChips().some(b => own(b) === label && b.getAttribute('aria-pressed') === 'true');");

    /// <summary>Every text on the page: what its card says and holds.</summary>
    private static readonly string CardsScript = Script("", """
        const cards = [...document.querySelectorAll('article.widget-card')].map(card => {
            const row = card.querySelector('.ss-row');
            const shows = card.querySelector('.shows-in');
            const controls = {};
            for (const label of card.querySelectorAll('label')) {
                const key = own(label);
                const box = label.querySelector('select, textarea, input');
                if (key && box) controls[key] = String(box.type === 'checkbox' ? box.checked : box.value);
            }
            return {
                name: card.querySelector('input.title-input')?.value ?? '',
                selected: card.classList.contains('is-selected'),
                chips: row ? [...row.querySelectorAll('.ss-chip')].map(c => clean(c.textContent)) : [],
                on: shows ? [...shows.querySelectorAll('button.scene-chip[aria-pressed=true]')].map(own) : [],
                all: shows ? [...shows.querySelectorAll('button.scene-chip')].map(own) : [],
                summary: shows ? clean([...shows.children].filter(c => c.tagName === 'SPAN' && c.classList.contains('ss-muted')).map(c => c.textContent).join(' ')) : '',
                swatch: clean(card.querySelector('.text-swatch')?.textContent),
                badges: [...card.querySelectorAll('.social-badge')].map(b => clean(b.textContent)),
                swatchNote: clean(card.querySelector('.social-swatch-note')?.textContent),
                controls,
                accountsLegend: clean(card.querySelector('fieldset.ss-fieldset legend')?.textContent),
                accounts: [...card.querySelectorAll('fieldset.ss-fieldset label.ss-check')].map(l => ({ name: own(l), on: !!l.querySelector('input')?.checked })),
                buttons: [...card.querySelectorAll('.compact-row fluent-button')].map(b => clean(b.textContent)).filter(t => t.length > 0),
                hint: clean(card.querySelector('p.field-hint')?.textContent),
            };
        });
        return JSON.stringify(cards);
        """);

    /// <summary>What the picture of the stage shows: its items with their classes, text and social accounts.</summary>
    private static readonly string PreviewScript = Script("", """
        const root = document.querySelector('.streamstudio-stage-preview');
        if (!root) return '';
        return JSON.stringify([...root.querySelectorAll('.ss-item')].map(el => ({
            kind: el.dataset.itemKind ?? '',
            classes: [...el.classList].join(' '),
            text: clean(el.querySelector('.ss-ticker-text, .ss-banner-text')?.textContent),
            accounts: [...el.querySelectorAll('.ss-social')].map(s => ({
                network: s.dataset.network ?? '',
                logo: !!s.querySelector('img.ss-social-icon'),
                badge: clean(s.querySelector('.ss-social-badge')?.textContent),
                label: clean(s.querySelector('.ss-social-label')?.textContent),
            })),
        })));
        """);

    /// <summary>Sets one control on one text's card: a box by its words, a list by its value or a tick to on or off.</summary>
    private static readonly string SetControlScript = Script("[name, label, value]", """
        const card = cardOf(name);
        if (!card) return 'There is no card called ' + name + '.';
        const holder = [...card.querySelectorAll('label')].find(l => own(l) === label);
        const box = holder?.querySelector('select, textarea, input');
        if (!box) return 'There is no ' + label + ' on ' + name + '.';
        if (box.type === 'checkbox') {
            if (box.checked !== (value === 'true')) box.click();
            return '';
        }
        const proto = box instanceof HTMLSelectElement ? HTMLSelectElement.prototype : box instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
        Object.getOwnPropertyDescriptor(proto, 'value').set.call(box, value);
        box.dispatchEvent(new Event('input', { bubbles: true }));
        box.dispatchEvent(new Event('change', { bubbles: true }));
        return '';
        """);

    private static readonly string SocialRowsScript = Script("", """
        return JSON.stringify([...document.querySelectorAll('section.social-card ul.social-list > li.social-row')].map(li => ({
            network: li.querySelector('select.social-network')?.value ?? '',
            handle: li.querySelector('input.social-handle')?.value ?? '',
            shown: clean(li.querySelector('.social-shown')?.textContent),
            off: !!li.querySelector('.social-shown.is-off'),
            on: !!li.querySelector('input[type=checkbox]')?.checked,
        })));
        """);

    private static readonly string TilesScript = Script("", """
        return JSON.stringify([...document.querySelectorAll('ul.scene-grid > li.scene-tile')].map(li => ({
            name: clean(li.querySelector('.scene-tile-name')?.textContent),
            program: li.classList.contains('is-program'),
            selected: li.classList.contains('is-selected'),
            pressed: li.querySelector('button.scene-tile-main')?.getAttribute('aria-pressed') ?? '',
            status: clean(li.querySelector('.scene-tile-status')?.textContent),
            tag: clean(li.querySelector('.scene-tile-selected')?.textContent),
        })));
        """);

    private static readonly string SceneActionsScript = Script("", """
        const bar = document.querySelector('.scene-actions');
        if (!bar) return '';
        return JSON.stringify({
            label: clean(bar.querySelector('.scene-actions-label')?.textContent),
            chip: clean(bar.querySelector('.ss-chip')?.textContent),
            buttons: [...bar.querySelectorAll('.scene-actions-buttons fluent-button')].map(b => ({ text: clean(b.textContent), disabled: b.hasAttribute('disabled') || b.getAttribute('aria-disabled') === 'true' })),
            hint: clean(bar.querySelector('.scene-actions-hint')?.textContent),
        });
        """);

    /// <summary>Where the middle of a scene's tile is, once it's scrolled into view.</summary>
    private static readonly string TileSpotScript = Script("name", """
        const main = tileOf(name)?.querySelector('button.scene-tile-main');
        if (!main) return '[]';
        main.scrollIntoView({ block: 'center' });
        const box = main.getBoundingClientRect();
        return JSON.stringify([box.x + box.width / 2, box.y + box.height / 2]);
        """);

    /// <summary>Finds a button with this label in a question the page asks (or anywhere on it) and presses it when asked to.</summary>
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

    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    private const string TextOnPageScript = "text => document.body.innerText.includes(text)";

    protected override string RootPrefix => "ss-text-";

    [Fact(Timeout = 600000)]
    public Task Each_scene_gets_its_own_text_and_a_social_media_bar() => RunAppAsync(SkipReason, WriteScenes, EachSceneAsync, TestContext.Current.CancellationToken);

    [Fact(Timeout = 600000)]
    public async Task The_live_scene_decides_what_shows_and_a_scene_can_be_picked_to_delete()
    {
        var overlayToken = NewOverlayToken();
        var overlayPort = 0;
        await RunAppAsync(SkipReason, async _ =>
        {
            WriteSettings(s => overlayPort = s.Overlay.Port);
            WriteScenes();
            WriteStudio();
            await SaveSecretsAsync(overlayToken);
        }, ct => LiveSceneAsync(overlayPort, overlayToken, ct), TestContext.Current.CancellationToken);
    }

    private async Task EachSceneAsync(CancellationToken ct)
    {
        await OpenTextAsync(ct);
        var bar = await WaitForViewAsync<Bar>(BarScript, b => b.Chips.Length == 4 && b.Chips.Any(c => c.Live), "the scenes, with the live one marked", ct, TimeSpan.FromSeconds(120));
        Log($"Scene bar: {Describe(bar)}");
        Same(new[] { AllScenes, Chatting, Gaming, BeRightBack }, bar.Chips.Select(c => c.Name), "The scene buttons");
        Same(new[] { AllScenes }, bar.Chips.Where(c => c.Active).Select(c => c.Name), "The picked scene button");
        Same(new[] { Chatting }, bar.Chips.Where(c => c.Live).Select(c => c.Name), "The scene showing right now");
        Same(TextWidgetTemplates.All.Select(t => t.Name), bar.Presets, "The buttons that add a text");
        Assert.Contains("Like and subscribe", bar.Presets);
        Assert.Equal("Add to every scene:", bar.AddLabel);
        Assert.StartsWith("Anything you add here shows in every scene.", bar.Note, StringComparison.Ordinal);
        await WaitForAsync(TextOnPageScript, TimeSpan.FromSeconds(15), "the first-text invitation", ct, "Add your first text");
        await ShootAsync("text-01-empty", ct);

        // A ticker made while Gaming is picked belongs to Gaming only.
        await PickAsync(Gaming, ct);
        bar = await WaitForViewAsync<Bar>(BarScript, b => b.AddLabel.Contains(Gaming, StringComparison.Ordinal), "the buttons to say they add to Gaming", ct);
        Assert.Equal("Showing what viewers see in “Gaming”. Anything you add here shows in this scene only.", bar.Note);
        Assert.Equal("Add to “Gaming”:", bar.AddLabel);
        var cards = await AddAsync("Like and subscribe", 1, ct);
        var ticker = cards[0];
        Log($"The ticker: {Describe(ticker)}");
        Assert.Contains("Scrolling ticker", ticker.Chips);
        Assert.Contains("Waits for its scene", ticker.Chips);
        Same(new[] { Gaming }, ticker.On, "The scenes the ticker shows in");
        Same(new[] { Chatting, Gaming, BeRightBack }, ticker.All, "The scenes the ticker can pick from");
        Assert.Equal("“Gaming”", ticker.Summary);
        Assert.Equal("Ticker", ticker.Controls["Kind"]);
        Assert.Equal("Enjoying the stream? Like and subscribe! 💜", ticker.Controls["Text"]);
        Assert.Contains("Remove from this scene", ticker.Buttons);
        var preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Classes.Contains("ss-ticker", StringComparison.Ordinal)), "the ticker on the picture of the stage", ct);
        Log($"The stage in Gaming: {Describe(preview)}");
        Assert.Contains("Like and subscribe", preview.First(i => i.Classes.Contains("ss-ticker", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
        await ShootAsync("text-02-ticker-in-gaming", ct);
        await ShootAsync("text-03-ticker-card", ct, scrollTo: "article.widget-card.is-selected", scrollBlock: "start");

        // The same ticker, offered in a scene it isn't in, can be shown there with one press.
        await PickAsync(Chatting, ct);
        await WaitForAsync(TextOnPageScript, TimeSpan.FromSeconds(15), "the note that nothing shows in Just chatting", ct, "Nothing shows in “Just chatting” yet.");
        await WaitForAsync(TextOnPageScript, TimeSpan.FromSeconds(15), "the list of what isn't in Just chatting", ct, "Not in “Just chatting”");
        await WaitForAsync(TextOnPageScript, TimeSpan.FromSeconds(15), "where the ticker shows now", ct, "Shows in: “Gaming”");
        await ClickWhenReadyAsync(".other-list", "Show in this scene", ct);
        cards = await CardsAsync(c => c.Length == 1 && c[0].Chips.Contains("Showing"), "the ticker to show in Just chatting", ct);
        ticker = cards[0];
        Same(new[] { Chatting, Gaming }, ticker.On, "The scenes the ticker shows in now");
        Assert.Equal("2 scenes", ticker.Summary);
        await ShootAsync("text-04-ticker-in-two-scenes", ct);

        // A social media bar made for every scene, with the accounts typed in under My social media.
        await PickAsync(null, ct);
        cards = await AddAsync("Social media bar", 2, ct);
        var social = cards.Single(c => c.Name.StartsWith("Social media bar", StringComparison.Ordinal));
        Log($"The social media bar: {Describe(social)}");
        Assert.Contains("Nothing to show", social.Chips);
        Assert.Equal("Every scene", social.Summary);
        Assert.Equal("Your social media shows here", social.SwatchNote);
        Assert.Equal("Add your accounts under “My social media” and they show up here.", social.Hint);
        Assert.Equal("Scroll", social.Controls["Layout"]);
        Assert.Equal("true", social.Controls["Show names next to the icons"]);
        Assert.Equal("true", social.Controls["Coloured icons"]);
        Assert.True(social.Controls.ContainsKey("Scroll speed"), "A scrolling bar has a scroll speed.");
        Assert.False(social.Controls.ContainsKey("Text"), "A social media bar has no words of its own to type.");

        await AddAccountAsync("twitch", "sample_channel", useEnter: false, 1, ct);
        await AddAccountAsync("youtube", "sample", useEnter: true, 2, ct);
        var rows = await WaitForViewAsync<SocialRow[]>(SocialRowsScript, r => r.Length == 2, "both accounts", ct);
        Log($"The accounts: {Describe(rows)}");
        Same(new[] { "twitch", "youtube" }, rows.Select(r => r.Network), "The accounts' networks");
        Same(new[] { "sample_channel", "@sample" }, rows.Select(r => r.Shown), "What the accounts show");
        Assert.All(rows, r => Assert.True(r.On && !r.Off, "A new account is switched on."));
        await ShootAsync("text-05-my-social-media", ct, scrollTo: "section.social-card", scrollBlock: "start");

        cards = await CardsAsync(c => c.Any(x => x.Name == social.Name && x.Badges.Length == 2), "both accounts on the bar's card", ct);
        social = cards.Single(c => c.Name == social.Name);
        Log($"The social media bar with accounts: {Describe(social)}");
        Assert.Contains("Showing", social.Chips);
        Same(new[] { "sample_channel", "@sample" }, social.Badges, "The accounts on the bar's card");
        Assert.Equal("Accounts in this bar", social.AccountsLegend);
        Same(new[] { "Twitch: sample_channel", "YouTube: @sample" }, social.Accounts.Select(a => a.Name), "The accounts to pick from");
        Assert.All(social.Accounts, a => Assert.True(a.On, $"{a.Name} should be in the bar."));
        preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Accounts.Length == 2), "both accounts on the picture of the stage", ct);
        Log($"The stage with the social media bar: {Describe(preview)}");
        var bars = preview.First(i => i.Accounts.Length == 2);
        Assert.Contains("ss-socials-scroll", bars.Classes, StringComparison.Ordinal);
        Same(new[] { "twitch", "youtube" }, bars.Accounts.Select(a => a.Network), "The networks on the stage");
        await ShootAsync("text-06-social-bar-scrolling", ct, scrollTo: "article.widget-card.is-selected", scrollBlock: "start");
        await ShootAsync("text-07-stage-with-social-bar", ct, scrollTo: ".streamstudio-stage-preview", scrollBlock: "center");

        // Standing still, with only the icons, and only one account.
        await SetControlAsync(social.Name, "Layout", "Static");
        preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Classes.Contains("ss-socials-static", StringComparison.Ordinal)), "the bar to stand still", ct);
        Assert.DoesNotContain(preview, i => i.Classes.Contains("ss-socials-scroll", StringComparison.Ordinal));
        cards = await CardsAsync(c => c.Any(x => x.Name == social.Name && x.Controls["Layout"] == "Static" && !x.Controls.ContainsKey("Scroll speed")), "the layout to change on the card", ct);
        await SetControlAsync(social.Name, "Show names next to the icons", "false");
        cards = await CardsAsync(c => c.Any(x => x.Name == social.Name && x.Badges.SequenceEqual(new[] { "Twitch", "YouTube" })), "the card to show only the networks' names", ct);
        preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Accounts.Length == 2 && i.Accounts.All(a => a.Label.Length == 0)), "the stage to show only the icons", ct);
        await SetControlAsync(social.Name, "YouTube: @sample", "false");
        cards = await CardsAsync(c => c.Any(x => x.Name == social.Name && x.Badges.SequenceEqual(new[] { "Twitch" })), "the bar to leave YouTube out", ct);
        preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Classes.Contains("ss-socials", StringComparison.Ordinal) && i.Accounts.Length == 1), "the stage to leave YouTube out", ct);
        Same(new[] { "twitch" }, preview.First(i => i.Classes.Contains("ss-socials", StringComparison.Ordinal)).Accounts.Select(a => a.Network), "The networks left on the stage");
        await ShootAsync("text-08-social-bar-static-icons", ct, scrollTo: "article.widget-card.is-selected", scrollBlock: "start");
        await ShootAsync("text-09-stage-static-icons", ct, scrollTo: ".streamstudio-stage-preview", scrollBlock: "center");

        // Everything back as it was, so the account picks fall back to "every account".
        await SetControlAsync(social.Name, "YouTube: @sample", "true");
        await SetControlAsync(social.Name, "Show names next to the icons", "true");
        await SetControlAsync(social.Name, "Layout", "Scroll");
        cards = await CardsAsync(c => c.Any(x => x.Name == social.Name && x.Badges.Length == 2 && x.Controls["Layout"] == "Scroll"), "the bar to be as it was", ct);

        // A scene title for every scene says which scene viewers are in. Just chatting went on air long ago, so its 5 seconds there are over.
        cards = await AddAsync("Scene title", 3, ct);
        var title = cards.Single(c => c.Name.StartsWith("Scene title", StringComparison.Ordinal));
        Log($"The scene title: {Describe(title)}");
        Assert.Equal("Shown at scene start", StatusOf(cards, "Scene title"));
        Assert.Equal("Banner", title.Controls["Kind"]);
        Assert.Equal("{scene}", title.Controls["Text"]);
        Assert.Equal("5", title.Controls["Only at scene start (seconds)"]);
        Assert.Equal("Slide", title.Controls["Animation"]);
        Assert.Equal("Every scene", title.Summary);

        await PickAsync(Gaming, ct);
        cards = await CardsAsync(c => c.Length == 3 && c.Any(x => x.Name == title.Name && x.Swatch == Gaming), "the scene title to say Gaming", ct);
        preview = await WaitForViewAsync<Shown[]>(PreviewScript, items => items.Any(i => i.Classes.Contains("ss-banner", StringComparison.Ordinal) && i.Text == Gaming), "the scene title on the stage to say Gaming", ct);
        Log($"The stage in Gaming, with everything: {Describe(preview)}");
        await ShootAsync("text-10-gaming-with-everything", ct, scrollTo: ".streamstudio-stage-preview", scrollBlock: "center");
        await ShootAsync("text-10b-scene-title-card", ct, scrollTo: "article.widget-card.is-selected", scrollBlock: "start");

        // Kept for the next start: the texts, which scenes they are in, and the accounts.
        var saved = await WaitForStudioAsync(s => s.Texts.Count == 3 && s.Socials.Count == 2 && s.Texts.Any(t => t.Kind == TextKind.Socials && t.SocialIds is null && t.SocialLayout == SocialLayout.Scroll && t.ShowHandles), "the texts and accounts to be saved", ct);
        var savedTicker = saved.Texts.Single(t => t.Kind == TextKind.Ticker);
        Assert.True(new HashSet<string>(savedTicker.Scenes ?? []).SetEquals([Chatting, Gaming]), $"The ticker's scenes were saved as {Describe(savedTicker.Scenes)}.");
        var savedBar = saved.Texts.Single(t => t.Kind == TextKind.Socials);
        Assert.Null(savedBar.Scenes);
        var savedTitle = saved.Texts.Single(t => t.Text == "{scene}");
        Assert.Null(savedTitle.Scenes);
        Assert.Equal(5, savedTitle.SceneIntroSeconds);
        Same(new[] { "twitch:sample_channel", "youtube:sample" }, saved.Socials.Select(s => $"{s.Network}:{s.Handle}"), "The saved accounts");

        await AssertHealthyAsync();
    }

    private async Task LiveSceneAsync(int overlayPort, string overlayToken, CancellationToken ct)
    {
        await using var overlay = await AlertsE2ETests.OverlayListener.ConnectAsync(overlayPort, overlayToken, ct);

        // Just chatting is live: what belongs to it shows, what belongs to Be right back waits, and the scene title's 5 seconds there run out.
        await OpenTextAsync(ct);
        var bar = await WaitForViewAsync<Bar>(BarScript, b => b.Chips.Length == 4 && b.Chips.Any(c => c.Live), "the scenes, with the live one marked", ct, TimeSpan.FromSeconds(120));
        Same(new[] { Chatting }, bar.Chips.Where(c => c.Live).Select(c => c.Name), "The scene showing right now");
        var cards = await CardsAsync(c => c.Length == 4 && StatusOf(c, "Scene title") == "Shown at scene start", "the four texts, with the scene title's 5 seconds over", ct);
        Log($"Cards while {Chatting} is live: {Describe(cards)}");
        Assert.Equal("Showing", StatusOf(cards, "Like and subscribe"));
        Assert.Equal("Showing", StatusOf(cards, "Social media bar"));
        Assert.Equal("Waits for its scene", StatusOf(cards, BeRightBack));
        Assert.Equal("“Be right back”", cards.Single(c => c.Name == BeRightBack).Summary);
        await ShootAsync("text-11-live-in-just-chatting", ct);

        var told = await WaitForMessageAsync(overlay, "state", m => Str(m, "scene") == Chatting, "the stream's overlay to learn that Just chatting is live", ct, TimeSpan.FromSeconds(60));
        Assert.Equal(2, (told["socialAccounts"] as JsonArray)?.Count);
        var told4 = (told["state"]?["texts"] as JsonArray) ?? throw new InvalidOperationException("The overlay's state has no texts.");
        Assert.Equal(4, told4.Count);
        var toldBrb = told4.OfType<JsonObject>().Single(t => Str(t, "name") == BeRightBack);
        Same(new[] { BeRightBack }, (toldBrb["scenes"] as JsonArray)?.Select(s => s?.GetValue<string>() ?? "").ToArray() ?? [], "The scenes the overlay has for the banner");

        // The Studio page: the live scene is the one selected until another is picked, and it can't be deleted.
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        var tiles = await WaitForViewAsync<Tile[]>(TilesScript, t => t.Length == 3, "the three scenes", ct, TimeSpan.FromSeconds(120));
        await DismissOfferAsync();
        Log($"Tiles: {Describe(tiles)}");
        Same(new[] { Chatting, Gaming, BeRightBack }, tiles.Select(t => t.Name), "The scenes");
        Same(new[] { Chatting }, tiles.Where(t => t.Program).Select(t => t.Name), "The scene on air");
        Same(new[] { Chatting }, tiles.Where(t => t.Selected).Select(t => t.Name), "The selected scene");
        Assert.Equal("Selected", tiles.Single(t => t.Selected).Tag);
        var actions = await WaitForViewAsync<SceneActions>(SceneActionsScript, a => a.Label.Contains(Chatting, StringComparison.Ordinal), "the buttons for the selected scene", ct);
        Log($"Actions: {Describe(actions)}");
        Assert.DoesNotContain(actions.Buttons, b => b.Text == "Show to viewers");
        Assert.True(actions.Buttons.Single(b => b.Text == "Delete").Disabled, "The scene on air can't be deleted.");
        Assert.Contains("Switch to another scene first", actions.Hint, StringComparison.Ordinal);
        await ShootAsync("studio-01-live-scene-selected", ct);

        // Clicking another scene only selects it: what viewers see stays, and it can be deleted.
        await ClickTileAsync(Gaming, twice: false, ct);
        tiles = await WaitForViewAsync<Tile[]>(TilesScript, t => t.Any(x => x.Name == Gaming && x.Selected), "Gaming to be selected", ct);
        Same(new[] { Gaming }, tiles.Where(t => t.Selected).Select(t => t.Name), "The selected scene");
        Same(new[] { Chatting }, tiles.Where(t => t.Program).Select(t => t.Name), "The scene on air");
        actions = await WaitForViewAsync<SceneActions>(SceneActionsScript, a => a.Label.Contains(Gaming, StringComparison.Ordinal), "the buttons for Gaming", ct);
        Assert.False(actions.Buttons.Single(b => b.Text == "Show to viewers").Disabled);
        Assert.False(actions.Buttons.Single(b => b.Text == "Delete").Disabled, "A scene that isn't on air can be deleted.");
        Assert.Equal("", actions.Hint);
        await ShootAsync("studio-02-other-scene-selected", ct);

        // Two clicks on a scene show it to viewers (the button does the same).
        await ClickTileAsync(BeRightBack, twice: true, ct);
        if (!await ProgramIsAsync(BeRightBack, TimeSpan.FromSeconds(10), ct))
        {
            Log("Two clicks didn't switch the scene; used the button instead.");
            await ClickWhenReadyAsync(".scene-actions", "Show to viewers", ct);
            Assert.True(await ProgramIsAsync(BeRightBack, TimeSpan.FromSeconds(30), ct), "Be right back never went on air.");
        }

        var toldBrbLive = await WaitForMessageAsync(overlay, "state", m => Str(m, "scene") == BeRightBack, "the stream's overlay to learn that Be right back is live", ct, TimeSpan.FromSeconds(30));
        var titleEnds = toldBrbLive["sceneSince"]!.GetValue<DateTimeOffset>().AddSeconds(5);

        // Back on Text & banners the live scene moved, and so did what shows. The scene title came in with Be right back
        // for 5 seconds, and its card changes by itself once they're over.
        await NavigateAsync("/text");
        bar = await WaitForViewAsync<Bar>(BarScript, b => b.Chips.Any(c => c.Live && c.Name == BeRightBack), "Be right back to be marked as showing", ct);
        cards = await CardsAsync(c => c.Length == 4 && StatusOf(c, BeRightBack) == "Showing", "Be right back's banner to show", ct);
        var seenAt = DateTimeOffset.UtcNow;
        Log($"Cards while {BeRightBack} is live: {Describe(cards)}");
        Assert.Equal("Waits for its scene", StatusOf(cards, "Like and subscribe"));
        Assert.Equal("Showing", StatusOf(cards, "Social media bar"));
        if (seenAt < titleEnds.AddSeconds(-1)) Assert.Equal("Showing", StatusOf(cards, "Scene title"));
        else Log("The cards came too late to see the scene title's 5 seconds, so only the change after them is checked.");
        await ShootAsync("text-12-live-in-be-right-back", ct);
        cards = await CardsAsync(c => c.Length == 4 && StatusOf(c, "Scene title") == "Shown at scene start", "the scene title's 5 seconds in Be right back to be over", ct);
        Assert.True(DateTimeOffset.UtcNow >= titleEnds, "The scene title's card changed before its 5 seconds were over.");

        // Pick Gaming and delete it: it goes, and the selection returns to the scene on air.
        await NavigateAsync("/studio");
        await WaitForViewAsync<Tile[]>(TilesScript, t => t.Length == 3, "the scenes on the Studio page", ct, TimeSpan.FromSeconds(60));
        await ClickTileAsync(Gaming, twice: false, ct);
        await WaitForViewAsync<Tile[]>(TilesScript, t => t.Any(x => x.Name == Gaming && x.Selected), "Gaming to be selected", ct);
        await ClickWhenReadyAsync(".scene-actions", "Delete", ct);
        await WaitForAsync(DialogButtonScript, TimeSpan.FromSeconds(15), "the question about deleting Gaming", ct, new object?[] { "Delete scene", false });
        await ShootAsync("studio-03-delete-question", ct);
        Assert.True(await Page.EvaluateAsync<bool>(DialogButtonScript, new object?[] { "Delete scene", true }), "Couldn't confirm deleting the scene.");
        tiles = await WaitForViewAsync<Tile[]>(TilesScript, t => t.Length == 2, "Gaming to be gone", ct);
        Same(new[] { Chatting, BeRightBack }, tiles.Select(t => t.Name), "The scenes left");
        Same(new[] { BeRightBack }, tiles.Where(t => t.Selected).Select(t => t.Name), "The selected scene after deleting");
        Same(new[] { BeRightBack }, tiles.Where(t => t.Program).Select(t => t.Name), "The scene on air after deleting");
        await ShootAsync("studio-04-after-delete", ct);

        await NavigateAsync("/text");
        bar = await WaitForViewAsync<Bar>(BarScript, b => b.Chips.Length == 3, "the scenes without Gaming", ct);
        Same(new[] { AllScenes, Chatting, BeRightBack }, bar.Chips.Select(c => c.Name), "The scene buttons");
        cards = await CardsAsync(c => c.Length == 4 && c.Single(x => x.Name.StartsWith("Like and subscribe", StringComparison.Ordinal)).Summary == "“Just chatting”", "the ticker to name only the scenes that are left", ct);
        await ShootAsync("text-13-after-deleting-gaming", ct);

        await AssertHealthyAsync();
    }

    private async Task OpenTextAsync(CancellationToken ct)
    {
        await NavigateAsync("/text");
        await WaitForAsync("() => !!document.querySelector('section.scene-bar')", TimeSpan.FromSeconds(60), "the Text & banners page", ct);
    }

    private async Task DismissOfferAsync()
    {
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Closed the offer to add the overlay to OBS.");
    }

    private async Task PickAsync(string? scene, CancellationToken ct)
    {
        var label = scene ?? AllScenes;
        await WaitForAsync(PickSceneScript, TimeSpan.FromSeconds(20), $"the {label} button", ct, label);
        await WaitForAsync(PickedScript, TimeSpan.FromSeconds(20), $"{label} to be picked", ct, label);
    }

    private Task ClickWhenReadyAsync(string? scope, string text, CancellationToken ct) =>
        WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(20), $"{text} to be ready to press", ct, new object?[] { scope, text, false });

    private async Task<Card[]> AddAsync(string preset, int cardsAfter, CancellationToken ct)
    {
        await ClickWhenReadyAsync(".scene-add", preset, ct);
        return await CardsAsync(c => c.Length == cardsAfter && c.Any(x => x.Name.StartsWith(preset, StringComparison.Ordinal)), $"{preset} to be added", ct);
    }

    private Task<Card[]> CardsAsync(Func<Card[], bool> done, string what, CancellationToken ct) => WaitForViewAsync(CardsScript, done, what, ct);

    private async Task SetControlAsync(string card, string label, string value)
    {
        var problem = await Page.EvaluateAsync<string>(SetControlScript, new object?[] { card, label, value });
        Assert.True(string.IsNullOrEmpty(problem), $"Couldn't set {label} on {card}: {problem}");
    }

    /// <summary>Types an account into My social media. With <paramref name="useEnter"/> the Enter key adds it, as it does for her; the button is the way back if the key doesn't reach the page.</summary>
    private async Task AddAccountAsync(string network, string handle, bool useEnter, int rowsAfter, CancellationToken ct)
    {
        await Page.SelectOptionAsync("select[aria-label='Network to add']", network);
        await Page.FillAsync("input[aria-label='Name or address to add']", handle);
        if (useEnter)
        {
            var session = await EmulateAsync(1280, 800, ct);
            try
            {
                await Page.Locator("input[aria-label='Name or address to add']").PressAsync("Enter");
            }
            finally
            {
                await StopEmulatingAsync(session);
            }

            try
            {
                await WaitForViewAsync<SocialRow[]>(SocialRowsScript, r => r.Length == rowsAfter, $"{handle} to be added with Enter", ct, TimeSpan.FromSeconds(6));
                return;
            }
            catch (TimeoutException)
            {
                Log("Enter didn't add the account; used the button instead.");
            }
        }

        await ClickWhenReadyAsync("section.social-card .social-add", "Add account", ct);
        await WaitForViewAsync<SocialRow[]>(SocialRowsScript, r => r.Length == rowsAfter, $"{handle} to be added", ct);
    }

    private async Task ClickTileAsync(string scene, bool twice, CancellationToken ct)
    {
        var session = await EmulateAsync(1280, 800, ct);
        try
        {
            var spot = JsonSerializer.Deserialize<double[]>(await Page.EvaluateAsync<string>(TileSpotScript, scene), Web) ?? [];
            Assert.True(spot.Length == 2, $"There's no tile for {scene} to click.");
            if (twice) await Page.Mouse.DblClickAsync((float)spot[0], (float)spot[1]);
            else await Page.Mouse.ClickAsync((float)spot[0], (float)spot[1]);
        }
        finally
        {
            await StopEmulatingAsync(session);
        }
    }

    private async Task<bool> ProgramIsAsync(string scene, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await WaitForViewAsync<Tile[]>(TilesScript, t => t.Any(x => x.Name == scene && x.Program), $"{scene} to go on air", ct, timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Reads something off the page (as JSON) until it is what's wanted; fails with the last thing seen.</summary>
    private async Task<T> WaitForViewAsync<T>(string script, Func<T, bool> done, string what, CancellationToken ct, TimeSpan? timeout = null, object? arg = null)
        where T : class
    {
        var limit = timeout ?? TimeSpan.FromSeconds(20);
        var watch = Stopwatch.StartNew();
        var last = "nothing";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var json = await Page.EvaluateAsync<string>(script, arg);
                if (!string.IsNullOrEmpty(json))
                {
                    last = json;
                    if (JsonSerializer.Deserialize<T>(json, Web) is { } value && done(value)) return value;
                }
            }
            catch (PlaywrightException ex)
            {
                last = ex.Message;
            }

            if (watch.Elapsed > limit) throw new TimeoutException($"Timed out after {limit.TotalSeconds:0} s waiting for {what}. Last seen: {last}\n{AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    private async Task<StudioState> WaitForStudioAsync(Func<StudioState, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var state = ReadShared<StudioState>(Paths.StudioFile);
            if (done(state)) return state;
            if (watch.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new TimeoutException($"Timed out waiting for {what}. Saved: {Describe(state.Texts.Select(t => new { t.Name, t.Kind, t.Scenes, t.SocialIds, t.SocialLayout }))} and {Describe(state.Socials)}");
            }

            await Task.Delay(300, ct);
        }
    }

    private async Task AssertHealthyAsync()
    {
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "A page showed “Something went wrong on this page.”");
        Assert.Empty(PageErrors());
    }

    private void WriteScenes()
    {
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
    }

    /// <summary>Four texts and two accounts as they'd be after a first session: one in two scenes, one in Be right back only, two in every scene.</summary>
    private void WriteStudio()
    {
        var state = StudioState.CreateDefault();
        var boxes = new List<LayoutBox>();
        TextItem Made(string preset, string? scene)
        {
            var text = TextWidgetTemplates.Create(TextWidgetTemplates.All.Single(t => t.Name == preset), boxes, scene);
            boxes.Add(text.Box);
            return text;
        }

        var ticker = Made("Like and subscribe", Gaming);
        ticker.Scenes = [Chatting, Gaming];
        state.Texts.AddRange([ticker, Made("Social media bar", null), Made("Scene title", null), Made("Be right back", BeRightBack)]);
        state.Socials.Add(new SocialLink { Network = "twitch", Handle = "sample_channel" });
        state.Socials.Add(new SocialLink { Network = "youtube", Handle = "sample" });
        JsonFile.Save(Paths.StudioFile, state);
    }

    /// <summary>The engine's scene collection: three scenes, Just chatting on air.</summary>
    private static JsonObject Collection()
    {
        var scenes = new[] { Chatting, Gaming, BeRightBack };
        var sources = new JsonArray(new JsonObject
        {
            ["id"] = "color_source",
            ["versioned_id"] = "color_source_v3",
            ["name"] = "Background",
            ["enabled"] = true,
            ["settings"] = new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 },
        });
        foreach (var scene in scenes)
        {
            sources.Add(new JsonObject
            {
                ["id"] = "scene",
                ["versioned_id"] = "scene",
                ["name"] = scene,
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
            });
        }

        return new JsonObject
        {
            ["name"] = "Stream Studio",
            ["current_scene"] = Chatting,
            ["current_program_scene"] = Chatting,
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(scenes.Select(scene => (JsonNode)new JsonObject { ["name"] = scene }).ToArray()),
            ["groups"] = new JsonArray(),
            ["sources"] = sources,
        };
    }

    /// <summary>A token for the stream overlay like the ones Stream Studio makes, saved before it starts so the test can open the overlay as OBS does.</summary>
    private static string NewOverlayToken() => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);

    private async Task SaveSecretsAsync(string overlayToken)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        using var secrets = new SecretStore(Paths, provider.GetRequiredService<ISecretRegistry>(), provider.GetRequiredService<ILogger<SecretStore>>());
        secrets.Set(SecretNames.OverlayToken, overlayToken);
    }

    private static async Task<JsonObject> WaitForMessageAsync(AlertsE2ETests.OverlayListener overlay, string type, Func<JsonObject, bool> match, string what, CancellationToken ct, TimeSpan? timeout = null)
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

    private static T ReadShared<T>(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(QuitPathsFixture.ReadShared(path), StudioJson.File)
                    ?? throw new InvalidDataException($"{Path.GetFileName(path)} is empty.");
            }
            catch (Exception ex) when (attempt < 30 && ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Stream Studio is saving it right now.
                Thread.Sleep(100);
            }
        }
    }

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

    private static string Script(string parameters, string body) => $"({parameters}) => {{\n{Prelude}\n{body}\n}}";

    private static string Describe<T>(T value) => JsonSerializer.Serialize(value, Web);

    private static string? Str(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string StatusOf(Card[] cards, string name) => cards.Single(c => c.Name.StartsWith(name, StringComparison.Ordinal)).Chips.FirstOrDefault() ?? "";

    private static void Same(IEnumerable<string> expected, IEnumerable<string> actual, string what)
    {
        var wanted = expected.ToArray();
        var seen = actual.ToArray();
        Assert.True(wanted.SequenceEqual(seen), $"{what}: expected [{string.Join(" | ", wanted)}] but saw [{string.Join(" | ", seen)}].");
    }

    private sealed record Chip(string Name, bool Active, bool Live);

    private sealed record Bar(Chip[] Chips, string Note, string AddLabel, string[] Presets);

    private sealed record AccountPick(string Name, bool On);

    private sealed record Card(
        string Name,
        bool Selected,
        string[] Chips,
        string[] On,
        string[] All,
        string Summary,
        string Swatch,
        string[] Badges,
        string SwatchNote,
        Dictionary<string, string> Controls,
        string AccountsLegend,
        AccountPick[] Accounts,
        string[] Buttons,
        string Hint);

    private sealed record ShownAccount(string Network, bool Logo, string Badge, string Label);

    private sealed record Shown(string Kind, string Classes, string Text, ShownAccount[] Accounts);

    private sealed record SocialRow(string Network, string Handle, string Shown, bool Off, bool On);

    private sealed record Tile(string Name, bool Program, bool Selected, string Pressed, string Status, string Tag);

    private sealed record SceneButton(string Text, bool Disabled);

    private sealed record SceneActions(string Label, string Chip, SceneButton[] Buttons, string Hint);
}
