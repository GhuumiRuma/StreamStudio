using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.IntegrationTests.Shell;

public sealed class StickerMakerE2ETests : StudioAppTestBase
{
    protected override string RootPrefix => "ss-sticker-maker-e2e-";

    [Fact(Timeout = 600000)]
    public async Task StreamPictureStaysInItsFrameAndCanBeUsed()
    {
        FakeObsServer? fake = null;
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the sticker maker in the real app.", async _ =>
            {
                fake = await FakeObsServer.StartAsync(port: NextPort());
                fake.ScreenshotFails = true;
                WriteSettings(s =>
                {
                    s.VideoEngine = VideoEngineKind.OwnObs;
                    s.Obs.Port = fake.Port;
                    s.Obs.AutoConnect = true;
                    s.Obs.CloseObsOnQuit = false;
                });
            }, async ct =>
            {
                await NavigateAsync("/sticker-maker");
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(30), "the stream picture button", ct,
                    new object?[] { null, "Grab from the stream", false });
                await WaitForAsync("() => !!document.querySelector('.sticker-maker-feed [role=status]')",
                    TimeSpan.FromSeconds(30), "the waiting picture", ct);
                Assert.True(await Page.EvaluateAsync<bool>(ContainedScript, ".sticker-maker-feed [role=status]"));
                Assert.False(await Page.EvaluateAsync<bool>(ButtonEnabledScript));

                fake!.ScreenshotFails = false;
                await WaitForAsync("() => !!document.querySelector('.sticker-maker-feed img')", TimeSpan.FromSeconds(45), "a stream picture", ct);
                await WaitForAsync(ButtonEnabledScript, TimeSpan.FromSeconds(15), "Use this moment to become available", ct);
                foreach (var width in new[] { 1280, 1920 })
                {
                    var session = await EmulateAsync(width, 800, ct);
                    try { Assert.True(await Page.EvaluateAsync<bool>(ContainedScript, ".sticker-maker-feed img")); }
                    finally { await StopEmulatingAsync(session); }
                }
                Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { null, "Use this moment", false }));
                await WaitForAsync("() => !document.querySelector('section[aria-label=\"Choose the part to keep\"]').hidden",
                    TimeSpan.FromSeconds(15), "the crop editor", ct);

                // Nothing else is pressed or clicked: the notes must appear by themselves once the work is done.
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the sticker button to be ready", ct,
                    new object?[] { null, "Make a sticker", false });
                await WaitForAsync("() => document.body.innerText.includes('Sticker added')",
                    TimeSpan.FromSeconds(30), "the Sticker added note", ct);

                await Page.EvaluateAsync("() => { const s = [...document.querySelectorAll('select.ss-input')].find(x => [...x.options].some(o => o.value === 'square')); s.value = 'square'; s.dispatchEvent(new Event('change', { bubbles: true })); }");
                await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), "the emote button to be ready", ct,
                    new object?[] { null, "Save emote files", false });
                await WaitForAsync("() => document.body.innerText.includes('Saved to')",
                    TimeSpan.FromSeconds(30), "the Saved to note", ct);
                foreach (var size in new[] { 28, 56, 112 })
                {
                    Assert.Contains(Directory.EnumerateFiles(Paths.EmotesDir, "*.png", SearchOption.AllDirectories),
                        f => Path.GetFileName(f).EndsWith($"-{size}.png", StringComparison.Ordinal));
                }
            }, TestContext.Current.CancellationToken);
        }
        finally
        {
            if (fake is not null) await fake.DisposeAsync();
        }
    }

    private const string ButtonEnabledScript = """
        () => [...document.querySelectorAll('fluent-button')].some(b =>
            b.textContent.trim() === 'Use this moment' && !b.disabled && !b.hasAttribute('disabled'))
        """;

    private const string ContainedScript = """
        selector => {
            const frame = document.querySelector('.sticker-maker-feed');
            const picture = document.querySelector(selector);
            if (!frame || !picture) return false;
            const a = frame.getBoundingClientRect(), b = picture.getBoundingClientRect();
            return a.width > 0 && a.width <= 642 && b.width > 0 &&
                b.left >= a.left && b.top >= a.top && b.right <= a.right && b.bottom <= a.bottom;
        }
        """;
}
