using Microsoft.Playwright;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Presentation.Logging;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of the problem notes in the real, built app: after a run that never said goodbye the page shows
/// the calm "closed unexpectedly" message, and Settings has the Problems and logs card with its switches. The screenshots
/// (STREAMSTUDIO_SHOTS_DIR) show both.
/// </summary>
public sealed class ProblemsAndLogsE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test the problem notes in the real app.";

    protected override string RootPrefix => "ss0130-problems-e2e-";

    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(120);

    private readonly string _reportPath = Path.Combine(Path.GetTempPath(), "ss0130-report-" + Guid.NewGuid().ToString("N") + ".zip");

    [Fact(Timeout = 300000)]
    public async Task ShowsTheClosedUnexpectedlyMessageAndTheProblemsCard()
    {
        AppEnvironment["STREAMSTUDIO_TEST_SAVE_PATH"] = _reportPath;
        try
        {
            await RunAppAsync(SkipReason, Prepare, BodyAsync, TestContext.Current.CancellationToken);
        }
        finally
        {
            try { File.Delete(_reportPath); } catch (IOException) { }
        }
    }

    [Fact(Timeout = 300000)]
    public async Task A_start_that_fails_leaves_one_note_that_Settings_shows_and_deletes()
    {
        AppEnvironment["STREAMSTUDIO_TEST_FAIL_STARTUP"] = "1";
        await RunAppUntilItEndsAsync(SkipReason, Prepare, AfterTheFailedStartAsync, TestContext.Current.CancellationToken);
    }

    private async Task AfterTheFailedStartAsync(int exitCode, CancellationToken ct)
    {
        Assert.NotEqual(0, exitCode);
        var folder = Path.Combine(Paths.LogsDir, CrashReportWriter.FolderName);
        var notes = Directory.GetFiles(folder, "crash-*.txt");
        var note = Assert.Single(notes);
        var text = await File.ReadAllTextAsync(note, ct);
        Assert.Contains("Test startup failure requested.", text, StringComparison.Ordinal);
        Assert.Contains("fatal", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TwitchKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text, StringComparison.OrdinalIgnoreCase);

        AppEnvironment.Remove("STREAMSTUDIO_TEST_FAIL_STARTUP");
        await StartAgainAsync(ct);
        await NavigateAsync("/settings");
        await WaitForAsync($"() => document.body.innerText.includes({System.Text.Json.JsonSerializer.Serialize(ProblemsWords.ReportCount(1))})", TimeSpan.FromSeconds(30), "the card to count one note", ct);
        await Page.GetByRole(AriaRole.Button, new() { Name = ProblemsWords.DeleteReports, Exact = true }).ClickAsync();
        await WaitForAsync($"() => document.body.innerText.includes({System.Text.Json.JsonSerializer.Serialize(ProblemsWords.Deleted(1))})", TimeSpan.FromSeconds(30), "the note to be deleted", ct);
        var deletedNote = Page.Locator("#problems #problems-note[role=status]").Filter(new() { HasText = ProblemsWords.Deleted(1) });
        Assert.True(await deletedNote.IsVisibleAsync(), "The deleted note must show inside the Problems and logs card.");
        Assert.Empty(Directory.GetFiles(folder));
    }

    private void Prepare()
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);

        // A start time and no goodbye: the run before this one ended without a normal quit.
        File.WriteAllText(Path.Combine(Paths.LocalRoot, "session.marker"), DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"));

        // Made-up files for the saved report: one real kind, and decoys that must never go in.
        Directory.CreateDirectory(Paths.LogsDir);
        File.WriteAllText(Path.Combine(Paths.LogsDir, "streamstudio-made-up.log"), "made-up line\n");
        File.WriteAllText(Path.Combine(Paths.LogsDir, "shallot.json"), "PRIVATE SCRIPT");
        File.WriteAllText(Path.Combine(Paths.LogsDir, "settings.json"), TwitchKey);
    }

    private async Task BodyAsync(CancellationToken ct)
    {
        await NavigateAsync("/");
        await WaitForAsync($"() => document.body.innerText.includes({System.Text.Json.JsonSerializer.Serialize(ProblemsWords.PreviousRunMessage)})", TimeSpan.FromSeconds(30), "the closed-unexpectedly message", ct);
        await ShootAsync("problems-01-closed-unexpectedly", ct);

        await NavigateAsync("/settings");
        await WaitForAsync("() => !!document.querySelector('#problems #detailed-log')", TimeSpan.FromSeconds(30), "the Problems and logs card", ct);
        await ShootAsync("problems-02-card", ct, scrollTo: "#problems", scrollBlock: "start");

        await Page.ClickAsync("#detailed-log");
        await WaitForAsync("() => document.querySelector('#detailed-log').checked === true", TimeSpan.FromSeconds(10), "the extra-detail switch to stay on", ct);
        await Page.ClickAsync("#detailed-log");
        await WaitForAsync("() => document.querySelector('#detailed-log').checked === false", TimeSpan.FromSeconds(10), "the extra-detail switch to turn off", ct);

        await Page.ClickAsync("#save-problem-report");
        await WaitForAsync($"() => document.body.innerText.includes({System.Text.Json.JsonSerializer.Serialize(ProblemsWords.SavedReport)})", TimeSpan.FromSeconds(30), "the report to be saved", ct);
        var savedNote = Page.Locator("#problems [role=status]").Filter(new() { HasText = ProblemsWords.SavedReport });
        Assert.Equal(1, await savedNote.CountAsync());
        Assert.True(await savedNote.IsVisibleAsync(), "The saved note must be visible inside the Problems and logs card.");
        await ShootAsync("problems-03-report-saved", ct, scrollTo: "#problems", scrollBlock: "start");

        using var zip = System.IO.Compression.ZipFile.OpenRead(_reportPath);
        Assert.Contains(zip.Entries, e => e.FullName == "help-info.txt");
        Assert.Contains(zip.Entries, e => e.FullName == "logs/streamstudio-made-up.log");
        foreach (var entry in zip.Entries)
        {
            Assert.Matches(@"^(help-info\.txt|left-out\.txt|(notes|logs|engine-logs|engine-crashes)/[^/]+)$", entry.FullName);
            Assert.DoesNotContain("shallot", entry.FullName, StringComparison.OrdinalIgnoreCase);
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync(ct);
            Assert.DoesNotContain(TwitchKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(FakeToken, text, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE SCRIPT", text, StringComparison.Ordinal);
        }
    }
}
