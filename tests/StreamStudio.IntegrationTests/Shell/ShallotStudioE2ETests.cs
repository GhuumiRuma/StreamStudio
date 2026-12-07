using StreamStudio.Core.Settings;
using StreamStudio.Core.Shallot;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end smoke test of News (ShallotStudio in code) in the real, built app (made-up data only): Broadcast,
/// Editions and Scripts draw, edition edits and removals can be taken back with Undo, and the theme can be changed.
/// </summary>
public sealed class ShallotStudioE2ETests : StudioAppTestBase
{
    private const string UndoTitle = "() => document.querySelector('[data-testid=undo-button]')?.title ?? ''";
    private const string RedoTitle = "() => document.querySelector('[data-testid=redo-button]')?.title ?? ''";

    protected override string RootPrefix => "ss-shallot-e2e-";

    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(180);

    [Fact(Timeout = 300000)]
    public async Task OpensAndDrawsAndARemovedStoryComesBackWithUndo()
    {
        await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test News in the real app.", () =>
        {
            WriteSettings(s => s.VideoEngine = VideoEngineKind.OwnObs);
        }, async ct =>
        {
            async Task ExpectTitle(string script, string contains, string what) =>
                await WaitForAsync($"() => ({script})().includes({System.Text.Json.JsonSerializer.Serialize(contains)})", TimeSpan.FromSeconds(15), what, ct);

            async Task<bool> SavedHasStory(string slug, bool expected)
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (true)
                {
                    var has = File.Exists(Paths.ShallotFile) && System.Text.RegularExpressions.Regex.IsMatch(QuitPathsFixture.ReadShared(Paths.ShallotFile), $"\"slug\"\\s*:\\s*\"{slug}\"");
                    if (has == expected || DateTime.UtcNow > deadline) return has;
                    await Task.Delay(200, ct);
                }
            }

            await NavigateAsync("/shallot");
            await WaitForAsync("() => location.pathname === '/shallot' && document.body.innerText.includes('Top story')", TimeSpan.FromSeconds(30), "the News page", ct);
            await ShootAsync("shallot-01-broadcast", ct);

            await NavigateAsync("/shallot/editions");
            await WaitForAsync("() => location.pathname === '/shallot/editions' && !!document.querySelector('.news-edition-story-list button')", TimeSpan.FromSeconds(30), "the Editions page", ct);
            await Page.Locator(".news-edition-story-list button").First.ClickAsync();
            await ShootAsync("shallot-02-edition", ct);

            await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), "Delete", ct, new object?[] { null, "Delete", false });
            await ExpectTitle(UndoTitle, "Undo: Removed “Open” from the rundown (Ctrl+Z)", "the removal in the Undo button");
            Assert.False(await SavedHasStory("Open", expected: false), "The removed story is still in the saved rundown.");
            await ShootAsync("shallot-03-removed", ct);

            await Page.Locator("[data-testid=undo-button]").ClickAsync();
            await ExpectTitle(RedoTitle, "Redo: Removed “Open” from the rundown (Ctrl+Y)", "the removal in the Redo button");
            Assert.True(await SavedHasStory("Open", expected: true), "Undo didn't bring the story back.");
            await ShootAsync("shallot-04-undone", ct);

            // A typed edit is one step; a live control (taking graphics off) never joins the list.
            var headline = Page.GetByLabel("Headline", new() { Exact = true });
            await headline.FillAsync("Made-up headline");
            await headline.PressAsync("Tab");
            await ExpectTitle(UndoTitle, "Undo: Changed the headline of", "the typed edit in the Undo button");
            await NavigateAsync("/shallot");
            await WaitForAsync("() => location.pathname === '/shallot' && document.body.innerText.includes('Take graphics off')", TimeSpan.FromSeconds(30), "the Broadcast page", ct);
            await Page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Take graphics off", Exact = true }).ClickAsync();
            await Task.Delay(1000, ct);
            await ExpectTitle(UndoTitle, "Undo: Changed the headline of", "the live control to stay out of the list");
            await Page.Locator("[data-testid=undo-button]").ClickAsync();
            await ExpectTitle(RedoTitle, "Redo: Changed the headline of", "the typed edit in the Redo button");
            await Page.Locator("[data-testid=redo-button]").ClickAsync();
            await ExpectTitle(UndoTitle, "Undo: Changed the headline of", "the redo to bring the edit back");

            // The ticker leads with the slogan in the private preview, and the theme is one step like any other edit.
            await Page.Locator(".shallot-ticker-control fluent-switch").ClickAsync();
            await ExpectTitle(UndoTitle, "Undo: Turned the ticker on", "the ticker switch in the Undo button");
            await ShootAsync("shallot-05-ticker-preview", ct, scrollTo: ".shallot-program-panel", scrollBlock: "start");
            await Page.GetByLabel("Theme", new() { Exact = true }).SelectOptionAsync(ShallotThemes.ClassicId);
            await ExpectTitle(UndoTitle, "Undo: Changed the news theme", "the theme change in the Undo button");
            await WaitForAsync("() => !!document.querySelector('.news-theme-classic') && !document.querySelector('.news-letterhead')", TimeSpan.FromSeconds(15), "the classic look", ct);
            await ShootAsync("shallot-06-classic", ct, scrollTo: ".ss-page-header", scrollBlock: "start");

            await NavigateAsync("/shallot/scripts");
            await WaitForAsync("() => location.pathname === '/shallot/scripts' && document.body.innerText.includes('Files')", TimeSpan.FromSeconds(30), "the Scripts page", ct);
            await Page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "New script", Exact = true }).ClickAsync();
            await Page.GetByLabel("Script name", new() { Exact = true }).FillAsync("Made-up script");
            await Page.Locator(".news-script-text").Last.FillAsync("Private words for the teleprompter.");
            await WaitForAsync("() => document.body.innerText.includes('Made-up script')", TimeSpan.FromSeconds(15), "the new script in the file column", ct);
            await ShootAsync("shallot-07-scripts", ct, scrollTo: ".ss-page-header", scrollBlock: "start");

            var problems = AppLogText().Split('\n')
                .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) || line.Contains("A page script problem", StringComparison.Ordinal))
                .ToArray();
            Assert.Empty(problems);
        }, TestContext.Current.CancellationToken);
    }

    private string AppLogText()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? string.Join('\n', logs.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => QuitPathsFixture.ReadShared(f.FullName)))
            : string.Empty;
    }
}
