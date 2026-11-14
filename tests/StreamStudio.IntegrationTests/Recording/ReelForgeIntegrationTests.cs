using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using StreamStudio.Core.Relay;

namespace StreamStudio.IntegrationTests.Recording;

public sealed class ReelForgeIntegrationTests
{
    [Fact(Timeout = 120000)]
    public async Task Bundled_editor_imports_local_recordings_offline_and_keeps_the_editing_project()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Enable editor integration tests with STREAMSTUDIO_INTEGRATION=1.");
        var assets = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_REELFORGE_DIR");
        var ffmpeg = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FFMPEG");
        Assert.SkipUnless(assets is not null && File.Exists(Path.Combine(assets, "index.html")), "Set STREAMSTUDIO_TEST_REELFORGE_DIR to the bundled editor folder.");
        Assert.SkipUnless(ffmpeg is not null && File.Exists(ffmpeg), "Set STREAMSTUDIO_TEST_FFMPEG to the media tool.");
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "reelforge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "Synthetic recording.mp4");
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        using var files = new PhysicalFileProvider(assets!);
        server.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        server.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        try
        {
            using (var process = new ProcessLauncher().Start(ffmpeg!, ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10",
                "-t", "3", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", file], root))
            {
                var errors = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync(ct);
                Assert.True(process.ExitCode == 0, await errors);
            }
            await server.StartAsync(ct);
            var origin = server.Urls.Single();
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true });
            var context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new() { Width = 1280, Height = 800 } });
            await context.RouteAsync("**/*", route =>
            {
                var url = route.Request.Url;
                return url.StartsWith(origin, StringComparison.Ordinal) || url.StartsWith("blob:", StringComparison.Ordinal) || url.StartsWith("data:", StringComparison.Ordinal)
                    ? route.ContinueAsync() : route.AbortAsync();
            });
            var page = await context.NewPageAsync();
            await page.AddInitScriptAsync("window.streamstudioMessages = []; window.chrome ??= {}; window.chrome.webview = { postMessage: message => window.streamstudioMessages.push(message) };");
            var failures = new List<string>();
            page.PageError += (_, error) => failures.Add(error);
            await page.GotoAsync(origin);
            await page.Locator("#streamstudio-recording").SetInputFilesAsync(file);
            try { await page.WaitForFunctionAsync("() => location.hash.startsWith('#/p/')"); }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException($"The editor did not open the recording. URL: {page.Url}; screen: {await page.Locator("body").InnerTextAsync()}; page failures: {string.Join("; ", failures)}", ex);
            }
            await page.Locator(".timeline").WaitForAsync();
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'imported')");
            await page.WaitForFunctionAsync("() => !document.querySelector('.frame-empty') && Number(document.querySelector('.timeline canvas')?.getAttribute('aria-valuemax')) >= 3");
            Assert.True(await page.EvaluateAsync<bool>("""
                async () => {
                    const request = indexedDB.open('reelforge', 2);
                    const database = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; });
                    const read = database.transaction('projects').objectStore('projects').getAll();
                    const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; });
                    database.close();
                    return projects.length === 1 && projects[0].main.length === 1 && projects[0].main[0].duration > 2.9;
                }
                """));
            Assert.True(await page.EvaluateAsync<bool>("async () => await window.streamstudioSave()"));
            await page.ReloadAsync();
            await page.Locator(".timeline").WaitForAsync();
            try { await page.WaitForFunctionAsync("() => !document.querySelector('.frame-empty') && Number(document.querySelector('.timeline canvas')?.getAttribute('aria-valuemax')) >= 3"); }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException($"The saved recording did not load. Screen: {await page.Locator("body").InnerTextAsync()}; page failures: {string.Join("; ", failures)}", ex);
            }
            Assert.Contains("Synthetic recording", await page.Locator("body").InnerTextAsync());
            Assert.Empty(failures);
            var shots = Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR");
            if (shots is not null)
            {
                Directory.CreateDirectory(shots);
                foreach (var size in new[] { new ViewportSize { Width = 1280, Height = 800 }, new ViewportSize { Width = 800, Height = 600 } })
                {
                    await page.SetViewportSizeAsync(size.Width, size.Height);
                    await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"reelforge-{size.Width}x{size.Height}.png") });
                }
            }
            await context.CloseAsync();
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
            Directory.Delete(root, recursive: true);
        }
    }
}
