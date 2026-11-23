using StreamStudio.Core.Settings;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>Edits across the soundboard, stickers and widgets, taken back and put back with the header buttons and Ctrl+Z / Ctrl+Y.</summary>
public sealed class UndoAcrossAreasE2ETests : StudioAppTestBase
{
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
                await WaitForAsync($"() => document.title.includes({System.Text.Json.JsonSerializer.Serialize(title)})", TimeSpan.FromSeconds(30), $"the {title} page", ct);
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
            await ShootAsync("undo-header-and-change-bar", ct, settle: "[data-testid=change-bar]");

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
}
