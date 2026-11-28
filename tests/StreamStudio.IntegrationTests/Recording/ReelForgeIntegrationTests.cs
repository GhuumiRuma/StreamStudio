using System.Diagnostics;
using System.Text;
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
            const string requestId = "editor-save-request";
            Assert.True(await page.EvaluateAsync<bool>($"async () => await window.streamstudioSave('{requestId}')"));
            await page.WaitForFunctionAsync($"() => window.streamstudioMessages.some(message => message.type === 'saved' && message.requestId === '{requestId}')");
            await page.EvaluateAsync("() => window.streamstudioSetInteractionEnabled(false)");
            Assert.True(await page.EvaluateAsync<bool>("() => document.body.inert"));
            await page.EvaluateAsync("() => window.streamstudioSetInteractionEnabled(true)");
            Assert.False(await page.EvaluateAsync<bool>("() => document.body.inert"));

            var savedProjectId = await page.EvaluateAsync<string>("async () => { const request = indexedDB.open('reelforge', 2); const db = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; }); const read = db.transaction('projects').objectStore('projects').getAll(); const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; }); db.close(); return projects[0].id; }");
            var currentProjectUrl = page.Url;
            var secondFile = Path.Combine(root, "Second recording.mp4");
            File.Copy(file, secondFile);
            await page.EvaluateAsync("""
                () => {
                    const put = IDBObjectStore.prototype.put;
                    window.streamstudioOriginalPut = put;
                    IDBObjectStore.prototype.put = function (...args) {
                        if (this.name === 'projects') throw new DOMException('Storage full', 'QuotaExceededError');
                        return put.apply(this, args);
                    };
                }
                """);
            await page.Locator("#streamstudio-recording").SetInputFilesAsync(secondFile);
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'import-failed')");
            var projectsAfterFailedSave = await page.EvaluateAsync<string>("async () => { const request = indexedDB.open('reelforge', 2); const db = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; }); const read = db.transaction('projects').objectStore('projects').getAll(); const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; }); db.close(); return JSON.stringify(projects.map(project => project.id)); }");
            Assert.Equal($"[\"{savedProjectId}\"]", projectsAfterFailedSave);
            Assert.Equal(currentProjectUrl, page.Url);
            Assert.Equal(0, await page.Locator(".frame-empty").CountAsync());
            await page.EvaluateAsync("() => { IDBObjectStore.prototype.put = window.streamstudioOriginalPut; delete window.streamstudioOriginalPut; }");

            await page.EvaluateAsync("""
                async () => {
                    const request = indexedDB.open('reelforge', 2);
                    const db = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; });
                    const read = db.transaction('projects').objectStore('projects').getAll();
                    const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; });
                    const other = { ...projects[0], id: 'unrelated-import-test', name: 'Unrelated project', main: [] };
                    const write = db.transaction('projects', 'readwrite').objectStore('projects').put(other);
                    await new Promise((resolve, reject) => { write.onsuccess = resolve; write.onerror = reject; });
                    db.close();
                    window.streamstudioMessages = [];
                    window.streamstudioImportGate = new Promise(resolve => { window.streamstudioReleaseImport = resolve; });
                    const slice = Blob.prototype.slice;
                    window.streamstudioOriginalSlice = slice;
                    Blob.prototype.slice = function (...args) {
                        const blob = slice.apply(this, args);
                        if (this instanceof File && this.name === 'Delayed recording.mp4') {
                            blob.stream = () => {
                                const reader = Blob.prototype.stream.call(blob).getReader();
                                return new ReadableStream({
                                    async pull(controller) {
                                        window.streamstudioImportPaused = true;
                                        await window.streamstudioImportGate;
                                        const result = await reader.read();
                                        if (result.done) controller.close(); else controller.enqueue(result.value);
                                    },
                                    cancel(reason) { return reader.cancel(reason); },
                                });
                            };
                        }
                        return blob;
                    };
                }
                """);
            var delayedFile = Path.Combine(root, "Delayed recording.mp4");
            File.Copy(file, delayedFile);
            await page.Locator("#streamstudio-recording").SetInputFilesAsync(delayedFile);
            await page.WaitForFunctionAsync("() => window.streamstudioImportPaused === true");
            await page.EvaluateAsync("() => { location.hash = '#/p/unrelated-import-test'; }");
            await page.WaitForFunctionAsync("() => document.body.innerText.includes('Unrelated project') && !!document.querySelector('.frame-empty')");
            await page.EvaluateAsync("() => window.streamstudioReleaseImport()");
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'import-failed')");
            Assert.Equal(1, await page.Locator(".frame-empty").CountAsync());
            Assert.True(await page.EvaluateAsync<bool>("async () => { const r = indexedDB.open('reelforge', 2); const d = await new Promise(resolve => { r.onsuccess = () => resolve(r.result); }); const read = d.transaction('projects').objectStore('projects').get('unrelated-import-test'); const project = await new Promise(resolve => { read.onsuccess = () => resolve(read.result); }); d.close(); return project.main.length === 0; }"));
            await page.EvaluateAsync("() => { Blob.prototype.slice = window.streamstudioOriginalSlice; delete window.streamstudioOriginalSlice; }");

            // Commentary cuts: the planned pieces arrive as back-to-back clips of the same recording.
            var cutFile = Path.Combine(root, "Cut recording.mp4");
            File.Copy(file, cutFile);
            await page.EvaluateAsync("() => { window.streamstudioMessages = []; window.streamstudioSetPlan({ segments: [{ start: 0, end: 0.8 }, { start: 1.2, end: 2 }, { start: 2.4, end: 3 }] }); }");
            await page.Locator("#streamstudio-recording").SetInputFilesAsync(cutFile);
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'imported')");
            var cuts = await page.EvaluateAsync<string>("""
                async () => {
                    const request = indexedDB.open('reelforge', 2);
                    const db = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; });
                    const read = db.transaction('projects').objectStore('projects').getAll();
                    const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; });
                    db.close();
                    const project = projects.find(p => p.name === 'Cut recording');
                    return project.main.map(m => `${m.type}:${m.in.toFixed(1)}+${m.duration.toFixed(1)}@${m.start.toFixed(1)}`).join(' ');
                }
                """);
            Assert.Equal("video:0.0+0.8@0.0 video:1.2+0.8@0.8 video:2.4+0.6@1.6", cuts);

            // The plan is used once: the next import is the whole recording again.
            var plainFile = Path.Combine(root, "Plain recording.mp4");
            File.Copy(file, plainFile);
            await page.EvaluateAsync("() => { window.streamstudioMessages = []; }");
            await page.Locator("#streamstudio-recording").SetInputFilesAsync(plainFile);
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'imported')");
            Assert.True(await page.EvaluateAsync<bool>("async () => { const r = indexedDB.open('reelforge', 2); const d = await new Promise(resolve => { r.onsuccess = () => resolve(r.result); }); const read = d.transaction('projects').objectStore('projects').getAll(); const projects = await new Promise(resolve => { read.onsuccess = () => resolve(read.result); }); d.close(); return projects.find(p => p.name === 'Plain recording').main.length === 1; }"));

            await page.GotoAsync(currentProjectUrl);
            await page.WaitForFunctionAsync("() => !document.querySelector('.frame-empty') && Number(document.querySelector('.timeline canvas')?.getAttribute('aria-valuemax')) >= 3");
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

    [Fact(Timeout = 120000)]
    public async Task Bundled_editor_adds_soundboard_sounds_as_back_to_back_sound_effects()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Enable editor integration tests with STREAMSTUDIO_INTEGRATION=1.");
        var assets = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_REELFORGE_DIR");
        Assert.SkipUnless(assets is not null && File.Exists(Path.Combine(assets, "index.html")), "Set STREAMSTUDIO_TEST_REELFORGE_DIR to the bundled editor folder.");
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "reelforge-sounds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var picture = Path.Combine(root, "Start.png");
        File.WriteAllBytes(picture, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl7Vt0AAAAASUVORK5CYII="));
        var bell = Path.Combine(root, "Bell.wav");
        var cheer = Path.Combine(root, "Cheer.wav");
        WriteWave(bell, 660);
        WriteWave(cheer, 880);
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
            await page.GotoAsync(origin);
            await page.EvaluateAsync("() => window.streamstudioSetSoundPlan({ names: ['Too early'] })");
            await page.Locator("#streamstudio-sounds").SetInputFilesAsync(bell);
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'sounds-import-failed' && message.reason === 'no-project')");
            await page.EvaluateAsync("() => { window.streamstudioMessages = []; }");
            var fileChooser = page.WaitForFileChooserAsync();
            await page.Locator("button.new-project:not(.alt)").ClickAsync();
            await (await fileChooser).SetFilesAsync(picture);
            await page.Locator(".timeline").WaitForAsync();
            await page.EvaluateAsync("""
                () => {
                    window.streamstudioMessages = [];
                    window.streamstudioSetSoundPlan({ names: ['Door bell', 'Crowd cheer'] });
                }
                """);
            await page.Locator("#streamstudio-sounds").SetInputFilesAsync(new[] { bell, cheer });
            await page.WaitForFunctionAsync("() => window.streamstudioMessages.some(message => message.type === 'sounds-imported')");
            Assert.True(await page.EvaluateAsync<bool>("async () => await window.streamstudioSave()"));
            var sounds = await page.EvaluateAsync<string>("""
                async () => {
                    const request = indexedDB.open('reelforge', 2);
                    const database = await new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = reject; });
                    const read = database.transaction('projects').objectStore('projects').getAll();
                    const projects = await new Promise((resolve, reject) => { read.onsuccess = () => resolve(read.result); read.onerror = reject; });
                    database.close();
                    return JSON.stringify(projects[0].audios.map(sound => [sound.name, sound.role, sound.start]));
                }
                """);
            Assert.Equal("""[["Door bell","sfx",0],["Crowd cheer","sfx",0.4]]""", sounds);
            await context.CloseAsync();
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
            Directory.Delete(root, recursive: true);
        }
    }

    private static void WriteWave(string path, double frequency)
    {
        const int sampleRate = 8_000;
        const double seconds = 0.4;
        var samples = (int)(sampleRate * seconds);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: false);
        var dataBytes = samples * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes);
        for (var i = 0; i < samples; i++)
        {
            writer.Write((short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * 8_000));
        }
    }
}
