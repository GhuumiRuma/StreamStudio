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

    [Fact(Timeout = 300000)]
    public async Task ShowsTheClosedUnexpectedlyMessageAndTheProblemsCard()
    {
        await RunAppAsync(SkipReason, Prepare, BodyAsync, TestContext.Current.CancellationToken);
    }

    private void Prepare()
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);

        // A start time and no goodbye: the run before this one ended without a normal quit.
        File.WriteAllText(Path.Combine(Paths.LocalRoot, "session.marker"), DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"));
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
    }
}
