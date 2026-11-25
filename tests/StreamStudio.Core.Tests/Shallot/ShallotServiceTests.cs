using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Shallot;

public sealed class ShallotServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-shallot-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task Private_run_down_and_script_survive_saving()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using (var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance))
        {
            var id = service.Current.Selected!.Id;
            service.Update(state =>
            {
                var item = state.Rundown.Single(x => x.Id == id);
                item.Headline = "A tested headline";
                item.Script = "PRIVATE SCRIPT: never send this to the viewer overlay.";
                item.RecordingPath = Path.Combine(_root, "takes", "lead.mp4");
                state.Prompter.Mirrored = true;
            });
            await service.FlushAsync();
        }

        using var reloaded = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        Assert.Equal("A tested headline", reloaded.Current.Selected!.Headline);
        Assert.Contains("PRIVATE SCRIPT", File.ReadAllText(paths.ShallotFile));
        Assert.True(reloaded.Current.Prompter.Mirrored);
        Assert.False(File.Exists(paths.StudioFile));
    }

    [Fact]
    public void Normalizes_rundown_values_and_repairs_ids()
    {
        var state = new ShallotState
        {
            Rundown =
            [
                new ShallotRundownItem { Id = "same", DurationSeconds = -1, Script = new string('x', 200_010) },
                new ShallotRundownItem { Id = "same", DurationSeconds = 999_999 },
            ],
            SelectedRundownId = "missing",
            OnAirRundownId = "missing",
            Graphics = new ShallotGraphics
            {
                TickerSpeed = double.NaN,
                TickerLines = ["   ", new string('h', 300)],
            },
            Prompter = new ShallotPrompter { FontSize = 500, ScrollSpeed = -20 },
            TransitionDurationMs = 20_000,
        };

        var normalized = ShallotService.Normalize(state);

        Assert.NotEqual(normalized.Rundown[0].Id, normalized.Rundown[1].Id);
        Assert.Equal(normalized.Rundown[0].Id, normalized.SelectedRundownId);
        Assert.Null(normalized.OnAirRundownId);
        Assert.Equal(60, normalized.Rundown[0].DurationSeconds);
        Assert.Equal(3600, normalized.Rundown[1].DurationSeconds);
        Assert.Equal(200_000, normalized.Rundown[0].Script.Length);
        Assert.Equal(120, normalized.Graphics.TickerSpeed);
        Assert.Single(normalized.Graphics.TickerLines);
        Assert.Equal(240, normalized.Graphics.TickerLines[0].Length);
        Assert.Equal((80d, 12d), (normalized.Prompter.FontSize, normalized.Prompter.ScrollSpeed));
        Assert.Equal(5000, normalized.TransitionDurationMs);
    }
}
