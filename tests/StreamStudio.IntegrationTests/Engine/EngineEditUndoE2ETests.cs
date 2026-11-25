using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.IntegrationTests.Overlay;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Undo and redo of a source's settings, its effects and the mixer on the real built-in engine: undoing everything must leave the
/// picture, the effects (kind, settings, order, on or off) and the volume and headphones exactly as they were.
/// </summary>
public sealed class EngineEditUndoE2ETests
{
#pragma warning disable xUnit1069
    [Fact(Timeout = 600000)]
    public async Task SettingsEffectsAndAudioUndoAndRedoToTheSamePictureAndMixer()
    {
        await DeviceSharingE2ETests.RunAsync(async (controller, studio, ct) =>
        {
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = "Show" }, ct);
            await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Back", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF0000FFL), ["sceneItemEnabled"] = true }, ct);
            await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Top", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF00FF00L), ["sceneItemEnabled"] = true }, ct);
            await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Mic", ["inputKind"] = "wasapi_input_capture", ["inputSettings"] = new JsonObject { ["device_id"] = "FakeMicDevice://mic" }, ["sceneItemEnabled"] = true }, ct);
            await studio.RefreshAsync(ct);

            var priorProbe = ObsAudioService.ProbeDebounce;
            ObsAudioService.ProbeDebounce = TimeSpan.FromMilliseconds(1);
            using var audio = new ObsAudioService(controller, studio, new IntegrationSettings(0), TimeProvider.System, NullLogger<ObsAudioService>.Instance);
            try
            {
                for (var i = 0; i < 100 && audio.State.Find("Mic") is null; i++) await Task.Delay(50, ct);
                Assert.NotNull(audio.State.Find("Mic"));

                var kept = new KeptLog<UndoHistory>();
                using var history = new UndoHistory(TimeProvider.System, kept, () => studio.SessionGeneration);
                var changes = new EngineChanges(studio, history, new EngineMap(() => studio.SessionGeneration), null, null, audio);

                var start = await SnapshotAsync(controller, ct);
                Save("engine-edit-1-start", start);

                await changes.ChangeInputSettingsAsync("Top", new JsonObject { ["color"] = 0xFF00C000L }, new JsonObject { ["color"] = 0xFF00FF00L }, cancellationToken: ct);
                await changes.AddEffectAsync("Top", "Green screen", "chroma_key_filter_v2", ObsEffects.GreenScreenSettings("green", null, 400, 80, 100), ct);
                await changes.AddEffectAsync("Top", "Tint", "color_filter_v2", new JsonObject { ["brightness"] = 0.3 }, ct);
                await changes.ChangeEffectSettingsAsync("Top", "Green screen", new JsonObject { ["similarity"] = 300 }, new JsonObject { ["similarity"] = 400 }, cancellationToken: ct);
                await changes.MoveEffectAsync("Top", "Tint", 1, 0, ct);
                await changes.RemoveEffectAsync("Top", "Green screen", ct);
                await changes.SetVolumeAsync("Mic", -12, ct);
                await changes.SetMonitoringAsync("Mic", true, ct);
                var end = await SnapshotAsync(controller, ct);
                Save("engine-edit-2-end", end);
                Assert.NotEqual(start.Picture, end.Picture);
                Assert.Equal(8, history.UndoItems.Count);

                for (var cycle = 0; cycle < 2; cycle++)
                {
                    for (var i = 0; i < 8; i++) { var r = await history.UndoAsync(ct); Assert.True(r.Done, kept.Describe("undo " + i, r)); }
                    var undone = await SnapshotAsync(controller, ct);
                    Save("engine-edit-3-undone", undone);
                    AssertSame(start, undone);

                    for (var i = 0; i < 8; i++) { var r = await history.RedoAsync(ct); Assert.True(r.Done, kept.Describe("redo " + i, r)); }
                    var redone = await SnapshotAsync(controller, ct);
                    Save("engine-edit-4-redone", redone);
                    AssertSame(end, redone);
                }
            }
            finally
            {
                ObsAudioService.ProbeDebounce = priorProbe;
            }
        });
    }

    private static void AssertSame(Snapshot expected, Snapshot actual)
    {
        Assert.Equal(expected.Settings, actual.Settings);
        Assert.Equal(expected.Filters, actual.Filters);
        Assert.Equal(expected.Audio, actual.Audio);
        Assert.True(expected.Picture == actual.Picture, "The picture changed.");
    }

    private sealed record Snapshot(string Settings, string[] Filters, string Audio, string Picture);

    private static async Task<Snapshot> SnapshotAsync(ObsController controller, CancellationToken ct)
    {
        var settings = (await controller.RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = "Top" }, ct)).GetProperty("inputSettings").ToString();
        var filters = (await controller.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = "Top" }, ct)).GetProperty("filters").EnumerateArray()
            .Select(f => string.Join('|', f.GetProperty("filterName").GetString(), f.GetProperty("filterKind").GetString(), f.GetProperty("filterEnabled").GetBoolean(), f.GetProperty("filterIndex").GetInt32(), f.GetProperty("filterSettings").ToString()))
            .ToArray();
        var volume = (await controller.RequestAsync("GetInputVolume", new JsonObject { ["inputName"] = "Mic" }, ct)).GetProperty("inputVolumeDb").GetDouble();
        var monitor = (await controller.RequestAsync("GetInputAudioMonitorType", new JsonObject { ["inputName"] = "Mic" }, ct)).GetProperty("monitorType").GetString();
        var picture = (await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = "Show", ["imageFormat"] = "png", ["imageWidth"] = 320, ["imageHeight"] = 180 }, ct)).GetProperty("imageData").GetString()!;
        return new Snapshot(settings, filters, $"{volume:0.0}|{monitor}", picture);
    }

    private static void Save(string name, Snapshot snapshot)
    {
        var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        var comma = snapshot.Picture.IndexOf(',', StringComparison.Ordinal);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), Convert.FromBase64String(comma >= 0 ? snapshot.Picture[(comma + 1)..] : snapshot.Picture));
    }

    private static JsonObject Color(long color) => new() { ["color"] = color, ["width"] = 1920, ["height"] = 1080 };
}
