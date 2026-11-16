using System.Globalization;
using StreamStudio.Core.Recording;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// The Record page in the real app (opt-in): records a video without going live, marks a moment, pauses and resumes,
/// stops, then prepares it for ReelForge from the page and finds it on Recordings &amp; clips. Pictures go to
/// STREAMSTUDIO_SHOTS_DIR.
/// </summary>
public sealed class RecordPageE2ETests : StudioAppTestBase
{
    private const string ButtonReadyScript = """
        text => [...document.querySelectorAll('fluent-button, button')].some(el =>
            (el.textContent || '').replace(/\s+/g, ' ').trim() === text && !el.hasAttribute('disabled') && el.getAttribute('aria-disabled') !== 'true')
        """;

    protected override string RootPrefix => "ss-record-";

    [Fact(Timeout = 600000)]
    public Task Records_marks_pauses_and_prepares_a_commentary_video() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the Record page.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, async ct =>
    {
        await NavigateAsync("/record");
        await WaitForAsync(ButtonReadyScript, TimeSpan.FromSeconds(120), "Start recording to be ready", ct, "Start recording");
        await WaitQuietlyAsync("() => !!document.querySelector('canvas.live-picture-canvas.has-frame')", TimeSpan.FromSeconds(60), "the live picture", ct);
        await ShootAsync("record-01-ready", ct);

        await ClickAsync("Start recording");
        await WaitForAsync("() => !!document.querySelector('.recorder.is-recording')", TimeSpan.FromSeconds(30), "the recording to start", ct);
        await WaitForAsync("() => (document.querySelector('.recorder-clock')?.textContent || '').trim() >= '0:02'", TimeSpan.FromSeconds(30), "the clock to count", ct);
        await ClickAsync("Mark this moment");
        await WaitForAsync("() => document.querySelectorAll('.recorder-marks li').length === 1", TimeSpan.FromSeconds(15), "the mark", ct);
        await ClickAsync("Pause");
        await WaitForAsync("() => !!document.querySelector('.recorder.is-paused')", TimeSpan.FromSeconds(15), "the pause", ct);
        await ShootAsync("record-02-paused", ct);
        await Task.Delay(2000, ct);
        await ClickAsync("Resume");
        await WaitForAsync("() => !!document.querySelector('.recorder.is-recording')", TimeSpan.FromSeconds(15), "the recording to resume", ct);
        await Task.Delay(2000, ct);
        await ClickAsync("Stop recording");
        await WaitForAsync("() => !!document.querySelector('#saved-title')", TimeSpan.FromSeconds(30), "the saved video", ct);
        await ShootAsync("record-03-saved", ct, scrollTo: "#saved-title");

        var video = Assert.Single(Directory.EnumerateFiles(Paths.StreamRecordingsDir, "Video-*.mp4"));
        var details = RecordingDetails.Read(video);
        Assert.Single(details.Marks);
        Log($"Saved a video with a mark at {details.Marks[0].ToString("0.0", CultureInfo.InvariantCulture)} s and {(details.VoiceTrack ? "a" : "no")} voice track.");

        await ClickAsync("Edit in ReelForge");
        await WaitForAsync("() => !!document.querySelector('.edit-options p[role=status]')", TimeSpan.FromSeconds(90), "the video to open in ReelForge", ct);
        var result = await Page.EvaluateAsync<string>("() => document.querySelector('.edit-options p[role=status]').textContent.trim()");
        Log($"Edit result: {result}");
        Assert.DoesNotContain("could not", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("couldn't", result, StringComparison.OrdinalIgnoreCase);

        await NavigateAsync("/recordings");
        await WaitForAsync("() => document.querySelectorAll('.recording-row').length === 1", TimeSpan.FromSeconds(15), "the recording list", ct);
        await ClickAsync("Edit in ReelForge");
        await WaitForAsync("() => !!document.querySelector('.recording-edit .edit-options')", TimeSpan.FromSeconds(15), "the edit options", ct);
        await ShootAsync("record-04-recordings", ct);
    }, TestContext.Current.CancellationToken);

    private async Task ClickAsync(string text) =>
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { null, text, false }), $"Couldn't press {text}.");
}
