using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>Edits across the soundboard, stickers and widgets, taken back and put back with the header buttons and Ctrl+Z / Ctrl+Y.</summary>
public sealed class UndoAcrossAreasE2ETests : StudioAppTestBase
{
    private const string ChangeBarScript = "() => !!document.querySelector('[data-testid=change-bar]')";

    protected override string RootPrefix => "ss-undo-areas-e2e-";

    private const string UndoTitle = "() => document.querySelector('[data-testid=undo-button]')?.title ?? ''";
    private const string RedoTitle = "() => document.querySelector('[data-testid=redo-button]')?.title ?? ''";

    [Fact(Timeout = 600000)]
    public async Task EditsInThreeAreasUndoAndRedoInOrder()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task Click(string scope, string text, bool prefix = false) =>
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), text, ct, new object?[] { scope.Length == 0 ? null : scope, text, prefix });

            // Wait until the page has switched (its own title), then press the button once, by its exact label.
            async Task Open(string path, string title)
            {
                await NavigateAsync(path);
                await WaitForAsync($"() => location.pathname === {System.Text.Json.JsonSerializer.Serialize(path)}", TimeSpan.FromSeconds(30), $"the {title} page", ct);
            }

            async Task ClickOnce(string text, string expected)
            {
                await Click("", text);
                await WaitForAsync($"() => ({UndoTitle})().includes({System.Text.Json.JsonSerializer.Serialize(expected)})", TimeSpan.FromSeconds(30), expected, ct);
            }

            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            await Open("/soundboard", "Soundboard");
            await ClickOnce("+ New board", "Undo: Added a soundboard (Ctrl+Z)");
            await ExpectTitle(UndoTitle, "Undo: Added a soundboard (Ctrl+Z)", "the soundboard change in the Undo button");

            await Open("/stickers", "Stickers");
            await ClickOnce("New group", "Undo: Added a sticker group (Ctrl+Z)");
            await ExpectTitle(UndoTitle, "Undo: Added a sticker group (Ctrl+Z)", "the sticker change in the Undo button");
            await WaitForAsync(ChangeBarScript, TimeSpan.FromSeconds(10), "the change bar", ct);
            await ShootAsync("undo-header-and-change-bar", ct, settle: ChangeBarScript);

            await Open("/goals", "Goals");
            await ClickOnce("Add Follower goal", "Undo: Added a goal (Ctrl+Z)");
            await ExpectTitle(UndoTitle, "Undo: Added a goal (Ctrl+Z)", "the goal change in the Undo button");

            // The header buttons take the changes back newest first, across areas.
            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }"));
            await ExpectTitle(UndoTitle, "Added a sticker group", "the sticker change next");
            await ExpectTitle(RedoTitle, "Redo: Added a goal (Ctrl+Y)", "the goal change ready to redo");
            await ShootAsync("undo-header-after-undo", ct);

            await Page.Keyboard.PressAsync("Control+Z");
            await ExpectTitle(UndoTitle, "Added a soundboard", "the soundboard change next");
            await Page.Keyboard.PressAsync("Control+Z");
            await ExpectTitle(UndoTitle, "nothing to undo", "an empty history");
            Assert.True(await Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=undo-button]').disabled"));

            await Page.Keyboard.PressAsync("Control+Y");
            await ExpectTitle(UndoTitle, "Undo: Added a soundboard (Ctrl+Z)", "the soundboard change back");
            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=redo-button]').click(); return true; }"));
            await ExpectTitle(UndoTitle, "Undo: Added a sticker group (Ctrl+Z)", "the sticker change back");
            await Page.Keyboard.PressAsync("Control+Y");
            await ExpectTitle(UndoTitle, "Undo: Added a goal (Ctrl+Z)", "everything back");
            await ExpectTitle(RedoTitle, "nothing to redo", "nothing left to redo");

            // Typing in a text box keeps its own Ctrl+Z and leaves the history alone.
            await Page.EvaluateAsync("() => { const i = document.createElement('input'); i.id = 'e2e-typing'; document.body.appendChild(i); i.focus(); }");
            await Page.Keyboard.TypeAsync("abc");
            await Page.Keyboard.PressAsync("Control+Z");
            Assert.Contains("Undo: Added a goal (Ctrl+Z)", await Page.EvaluateAsync<string>(UndoTitle));
            Assert.Equal("", await Page.EvaluateAsync<string>("() => document.getElementById('e2e-typing').value"));
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>A deleted sound that has a file: the change bar closes by itself, Undo in the header brings the sound and its file back, and it plays.</summary>
    [Fact(Timeout = 600000)]
    public async Task ADeletedSoundComesBackWithItsFileAndPlaysAfterUndoInTheHeader()
    {
        string mediaId = "";
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
            Directory.CreateDirectory(Paths.MediaDir);
            mediaId = MediaIds.New(".wav");
            File.WriteAllBytes(Path.Combine(Paths.MediaDir, mediaId), SilentWav());
            var state = StudioState.CreateDefault();
            state.SoundsOnStream = false;
            state.MasterVolume = 0;
            state.Soundboards[0].Sounds.Add(new SoundItem { Name = "Quiet bell", MediaId = mediaId, Volume = 0 });
            JsonFile.Save(Paths.StudioFile, state);
        }, async ct =>
        {
            const string tileShown = "() => [...document.querySelectorAll('section.sound-grid button.sound-tile strong')].some(el => el.textContent.trim() === 'Quiet bell')";
            const string clickTile = "() => { for (const t of document.querySelectorAll('section.sound-grid button.sound-tile')) { if ((t.querySelector('strong')?.textContent || '').trim() === 'Quiet bell') { t.click(); return true; } } return false; }";
            var file = Path.Combine(Paths.MediaDir, mediaId);

            await NavigateAsync("/soundboard");
            await WaitForAsync(tileShown, TimeSpan.FromSeconds(30), "the sound", ct);
            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('button[aria-label=\"Edit Quiet bell\"]').click(); return true; }"));
            await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), "Delete", ct, new object?[] { "#sound-editor", "Delete", false });
            await WaitForAsync($"() => !({tileShown})()", TimeSpan.FromSeconds(15), "the sound to be gone", ct);
            await WaitForAsync(ChangeBarScript, TimeSpan.FromSeconds(10), "the change bar", ct);

            // Left alone, the bar closes itself; the sound stays undoable and its file stays on disk.
            await WaitForAsync($"() => !({ChangeBarScript})()", TimeSpan.FromSeconds(20), "the change bar to close by itself", ct);
            Assert.True(File.Exists(file), "The sound's file should stay while Undo could bring it back.");

            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }"));
            await WaitForAsync(tileShown, TimeSpan.FromSeconds(15), "the sound to be back", ct);
            Assert.True(File.Exists(file), "The sound's file should be there after Undo.");

            // The page's player is stood in for, so nothing is heard; the sound must still be asked to play.
            Assert.True(await Page.EvaluateAsync<bool>("() => { window.__ssPlays = []; HTMLMediaElement.prototype.play = function () { window.__ssPlays.push(this.currentSrc || this.src); return Promise.resolve(); }; return true; }"));
            Assert.True(await Page.EvaluateAsync<bool>(clickTile));
            await WaitForAsync("() => (window.__ssPlays || []).length >= 1", TimeSpan.FromSeconds(10), "the restored sound to play", ct);

            // The file the sound was asked to play from must really be served, with all its bytes.
            var served = await Page.EvaluateAsync<long[]>("async () => { const r = await fetch(window.__ssPlays[0]); const b = await r.arrayBuffer(); return [r.status, b.byteLength]; }");
            Assert.Equal([200L, new FileInfo(file).Length], served);
        }, TestContext.Current.CancellationToken);
    }

    private static byte[] SilentWav()
    {
        const int rate = 48000, samples = rate / 2;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVE"u8);
            writer.Write("fmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(samples * 2); writer.Write(new byte[samples * 2]);
        }

        return stream.ToArray();
    }

    [Fact(Timeout = 600000)]
    public async Task SettingsChoicesUndoAndRedoFromTheHeader()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            await NavigateAsync("/settings");
            await WaitForAsync("() => !!document.querySelector('#theme')", TimeSpan.FromSeconds(30), "the settings page", ct);

            await Page.Locator("#theme").SelectOptionAsync("Dark");
            await ExpectTitle(UndoTitle, "Undo: Changed the colour theme (Ctrl+Z)", "the theme change");
            await Page.Locator("#close-window").SelectOptionAsync("Tray");
            await ExpectTitle(UndoTitle, "Undo: Changed what closing the window does (Ctrl+Z)", "the close change");
            await WaitForAsync(ChangeBarScript, TimeSpan.FromSeconds(10), "the change bar", ct);
            await ShootAsync("undo-settings-change-bar", ct, settle: ChangeBarScript);

            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }"));
            await ExpectTitle(UndoTitle, "Undo: Changed the colour theme (Ctrl+Z)", "the theme change next");
            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }"));
            await WaitForAsync("() => document.querySelector('#theme').value === 'System'", TimeSpan.FromSeconds(15), "the theme back to System", ct);

            Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=redo-button]').click(); return true; }"));
            await WaitForAsync("() => document.querySelector('#theme').value === 'Dark'", TimeSpan.FromSeconds(15), "the theme Dark again", ct);
        }, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task OneEditUndoAndRedoInEveryConvertedArea()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task Click(string text) =>
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), text, ct, new object?[] { null, text, false });

            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            async Task Open(string path)
            {
                await NavigateAsync(path);
                await WaitForAsync($"() => location.pathname === {System.Text.Json.JsonSerializer.Serialize(path)}", TimeSpan.FromSeconds(30), $"the {path} page", ct);
            }

            async Task Round(string description)
            {
                await ExpectTitle(UndoTitle, $"Undo: {description} (Ctrl+Z)", description);
                await Page.Keyboard.PressAsync("Control+Z");
                await ExpectTitle(RedoTitle, $"Redo: {description} (Ctrl+Y)", $"{description} ready to redo");
                await Page.Keyboard.PressAsync("Control+Y");
                await ExpectTitle(UndoTitle, $"Undo: {description} (Ctrl+Z)", $"{description} back");
            }

            async Task Count(string selector, int expected, string what) =>
                await WaitForAsync($"() => document.querySelectorAll({System.Text.Json.JsonSerializer.Serialize(selector)}).length === {expected}", TimeSpan.FromSeconds(15), what, ct);

            await Open("/timers");
            await Click("Stopwatch");
            await Count("article[data-item-id]", 1, "one timer");
            await Round("Added a timer");

            await Open("/screens");
            await Click("Add custom screen");
            await Round("Added a screen");

            await Open("/text");
            await Click("Follow me");
            await Count("article[data-item-id]", 1, "one text");
            await Round("Added a text");
            await Page.Locator("input[aria-label='Name or address to add']").FillAsync("made_up_name");
            await Click("Add account");
            await Page.EvaluateAsync("() => document.activeElement?.blur()");
            await Round("Added a social link");

            await Open("/goals");
            await Click("Add Follower goal");
            await Count("article[data-item-id]", 1, "one goal");
            await Round("Added a goal");

            await Open("/alerts");
            await Page.GetByLabel("Play alerts").SetCheckedAsync(!await Page.GetByLabel("Play alerts").IsCheckedAsync());
            await Round("Changed alerts");

            await Open("/chat");
            await Page.GetByLabel("Turn on chat overlay").CheckAsync();
            await Round("Changed the chat overlay");
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>A stage edit, a shortcut and a destination's server: each is one entry that Undo and Redo move.</summary>
    [Fact(Timeout = 600000)]
    public async Task AStageEditAShortcutAndADestinationServerUndoAndRedo()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task Click(string text) =>
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), text, ct, new object?[] { null, text, false });

            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            async Task Open(string path)
            {
                await NavigateAsync(path);
                await WaitForAsync($"() => location.pathname === {System.Text.Json.JsonSerializer.Serialize(path)}", TimeSpan.FromSeconds(30), $"the {path} page", ct);
            }

            async Task Round(string description)
            {
                await Page.EvaluateAsync("() => document.activeElement?.blur()");
                await ExpectTitle(UndoTitle, $"Undo: {description} (Ctrl+Z)", description);
                await Page.Keyboard.PressAsync("Control+Z");
                await ExpectTitle(RedoTitle, $"Redo: {description} (Ctrl+Y)", $"{description} ready to redo");
                await Page.Keyboard.PressAsync("Control+Y");
                await ExpectTitle(UndoTitle, $"Undo: {description} (Ctrl+Z)", $"{description} back");
            }

            // The stage editor: move a goal with the X box.
            await Open("/goals");
            await Click("Add Follower goal");
            await WaitForAsync("() => !!document.querySelector('.stage-box')", TimeSpan.FromSeconds(30), "the goal on the stage", ct);
            await Page.Locator(".stage-box").First.ClickAsync();
            var x = Page.Locator("input.stage-number").First;
            await WaitForAsync("() => !!document.querySelector('input.stage-number')", TimeSpan.FromSeconds(15), "the position boxes", ct);
            var before = await x.InputValueAsync();
            await x.FillAsync(before == "40" ? "60" : "40");
            await x.PressAsync("Tab");
            await Round("Resized or moved an item");
            await WaitForAsync(ChangeBarScript, TimeSpan.FromSeconds(10), "the change bar", ct);
            await ShootAsync("undo-stage-edit-change-bar", ct, settle: ChangeBarScript);

            // A shortcut.
            await Open("/shortcuts");
            await Page.Locator("button.hotkey-box").First.ClickAsync();
            await Page.Keyboard.PressAsync("Control+Alt+Shift+F10");
            await Round("Changed a shortcut");

            // A destination's server.
            await Open("/");
            await WaitForAsync("() => !!document.querySelector('#server-twitch')", TimeSpan.FromSeconds(30), "the Twitch server box", ct);
            await Page.EvaluateAsync("() => document.querySelector('#server-twitch').closest('details').open = true");
            await Page.Locator("#server-twitch").FillAsync("rtmp://example.invalid/app");
            await Page.Locator("#server-twitch").PressAsync("Tab");
            await Round("Changed a destination's server");
        }, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task RecentChangesAndTheItemMenuWorkWithTheKeyboard()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test undo in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task Click(string text) =>
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), text, ct, new object?[] { null, text, false });

            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            const string Cards = "() => document.querySelectorAll('article[data-item-id]').length";
            const string FirstTitle = "() => document.querySelector('article[data-item-id] input[data-item-rename]')?.value ?? ''";

            await NavigateAsync("/goals");
            await WaitForAsync("() => location.pathname === '/goals'", TimeSpan.FromSeconds(30), "the Goals page", ct);
            await Click("Add Follower goal");
            await ExpectTitle(UndoTitle, "Added a goal", "the first goal");
            await Click("Add Sub goal");
            await WaitForAsync($"() => ({Cards})() === 2", TimeSpan.FromSeconds(15), "two goals", ct);
            Assert.Equal("Follower goal", await Page.EvaluateAsync<string>(FirstTitle));

            // Alt+Up on the focused second card moves it up; one entry. Its keys are wired a moment after it appears.
            await WaitForAsync("() => !!document.querySelectorAll('article[data-item-id]')[1]?.hasAttribute('data-item-keys')", TimeSpan.FromSeconds(15), "the second goal's keys", ct);
            await Page.EvaluateAsync("() => document.querySelectorAll('article[data-item-id]')[1].focus()");
            await Page.Keyboard.PressAsync("Alt+ArrowUp");
            await ExpectTitle(UndoTitle, "Undo: Moved “Sub goal” up (Ctrl+Z)", "the move in the Undo button");
            Assert.Equal("Sub goal", await Page.EvaluateAsync<string>(FirstTitle));

            // Typing in a field never triggers the shortcuts: Delete only edits the text.
            await Page.Locator("article[data-item-id] input[data-item-rename]").First.ClickAsync();
            await Page.Keyboard.PressAsync("Delete");
            Assert.Equal(2, await Page.EvaluateAsync<int>(Cards));

            // The menu offers the same commands.
            await Page.Locator("[data-testid=item-menu-button]").First.ClickAsync();
            await WaitForAsync("() => !!document.querySelector('.ss-menu:popover-open [data-menu-item]')", TimeSpan.FromSeconds(10), "the item menu", ct);
            await ShootAsync("undo-item-menu", ct);
            await Page.Keyboard.PressAsync("Escape");

            // The Recent changes list names every change; "Undo up to here" takes back several at once.
            await Page.Locator("[data-testid=recent-changes-button]").ClickAsync();
            var lines = Page.Locator("[role=menu][aria-label='Recent changes'] [data-menu-item]");
            await WaitForAsync("() => document.querySelectorAll(\"[role=menu][aria-label='Recent changes'] [data-menu-item]\").length >= 3", TimeSpan.FromSeconds(10), "the recent changes", ct);
            await ShootAsync("undo-recent-changes", ct);
            await lines.Nth(2).ClickAsync();
            await ExpectTitle(UndoTitle, "nothing to undo", "everything taken back");
            await WaitForAsync($"() => ({Cards})() === 0", TimeSpan.FromSeconds(15), "no goals", ct);
            await WaitForAsync(ChangeBarScript, TimeSpan.FromSeconds(10), "the change bar", ct);
            await ShootAsync("undo-after-up-to-here", ct, settle: ChangeBarScript);
        }, TestContext.Current.CancellationToken);
    }
}