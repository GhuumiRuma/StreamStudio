using System.Diagnostics;
using Microsoft.Playwright;
using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in check of the Makeup and touch-up editor in the real, built app (see <see cref="StudioAppTestBase"/>). It adds the
/// effect to a picture and then uses it the way she would: ready-made and saved looks, each kind of control, Undo,
/// comparing, the look's menu (Esc has to close the menu and leave the Effects window open), tracking, the On and Off switch
/// in the list of effects (the editor has to follow it, and closing must not undo it), and coming back to the window to
/// find everything as she left it. With STREAMSTUDIO_TEST_FACE_IMAGE set to a portrait, the picture is a real
/// face and the test also checks the preview really shows makeup; without it the picture has no face, so the effect has to
/// leave it alone. Pictures of the editor go to STREAMSTUDIO_SHOTS_DIR.
/// </summary>
public sealed class FaceLookEditorE2ETests : StudioAppTestBase
{
    private const string FaceItem = "Face";
    private const string CameraItem = "Webcam";
    private const string Editor = ".look-layout";
    private const string TouchUpSection = ".look-main > section.look-section:nth-of-type(4)";
    private const string MakeupSection = ".look-main > section.look-section:nth-of-type(5)";
    private const string FirstName = "Date night";
    private const string SecondName = "Evening";
    private const double MinChanged = 0.002;

    private static readonly (int Width, int Height)[] Narrow = [(1280, 800)];

    private const string PreviewReadyScript = """
        () => {
            const img = document.querySelector('.look-preview img.live-picture-img');
            return !!img && img.complete && img.naturalWidth > 0;
        }
        """;

    private const string AddButtonScript = """
        text => [...document.querySelectorAll('.effects-add fluent-button, .effects-add button')].some(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === text)
        """;

    private const string ChipIsScript = """
        ([name, state]) => {
            const chip = [...document.querySelectorAll('.look-layout button.look-chip')].find(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === name);
            return !!chip && chip.getAttribute('aria-pressed') === state;
        }
        """;

    private const string ChipGoneScript = """
        name => ![...document.querySelectorAll('.look-layout button.look-chip')].some(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === name)
        """;

    private const string ClickChipScript = """
        name => {
            const chip = [...document.querySelectorAll('.look-layout button.look-chip')].find(el => (el.textContent || '').replace(/\s+/g, ' ').trim() === name);
            if (!chip) return false;
            chip.click();
            return true;
        }
        """;

    private const string PresetNamesScript = """
        () => [...document.querySelectorAll('.look-main > section.look-section:nth-of-type(1) button.look-chip')].map(el => (el.textContent || '').replace(/\s+/g, ' ').trim()).join('|')
        """;

    private const string NoChipPressedScript = """
        () => document.querySelectorAll('.look-layout button.look-chip[aria-pressed="true"]').length === 0
        """;

    private const string FeedbackIsScript = """
        text => (document.querySelector('.look-layout .look-feedback-text')?.textContent || '').trim() === text
        """;

    private const string SummaryScript = """
        () => (document.querySelector('.look-layout .look-summary')?.textContent || '').trim()
        """;

    private const string SummaryIsScript = """
        text => (document.querySelector('.look-layout .look-summary')?.textContent || '').trim() === text
        """;

    private const string CompareIsScript = """
        text => (document.querySelector('.look-layout button.look-compare')?.textContent || '').trim() === text
        """;

    /// <summary>The On or Off switch on an effect's row in the list of effects (not the editor's own “Show without”), when it can be used.</summary>
    private const string ListSwitchIsScript = """
        ([name, text]) => {
            const row = [...document.querySelectorAll('li.effects-row')].find(li => (li.querySelector('.effects-name')?.textContent || '').trim() === name);
            const button = row?.querySelector('button.item-toggle');
            return !!button && !button.disabled && (button.textContent || '').trim() === text;
        }
        """;

    private const string ClickListSwitchScript = """
        name => {
            const row = [...document.querySelectorAll('li.effects-row')].find(li => (li.querySelector('.effects-name')?.textContent || '').trim() === name);
            const button = row?.querySelector('button.item-toggle');
            if (!button || button.disabled) return false;
            button.click();
            return true;
        }
        """;

    /// <summary>The editor has no “Show without” and says the effect is switched off in the list.</summary>
    private const string SwitchedOffNoteIsScript = """
        text => !document.querySelector('.look-layout button.look-compare')
            && [...document.querySelectorAll('.look-layout .look-side p.look-note')].some(el => (el.textContent || '').trim() === text)
        """;

    private const string NoProblemScript = """
        () => !document.querySelector('.look-layout p.ss-problem')
        """;

    private const string StillOpenScript = """
        () => !!document.querySelector('.look-layout') && !!document.querySelector('button.studio-dialog-close')
        """;

    private const string FieldValueIsScript = """
        ([key, text]) => {
            const el = [...document.querySelectorAll('.look-layout input[type="range"]')].find(r => r.id.replace(/^look\d+-/, '') === key);
            return !!el && (el.closest('.look-field')?.querySelector('.look-value')?.textContent || '').trim() === text;
        }
        """;

    private const string SetRangeScript = """
        ([key, value]) => {
            const el = [...document.querySelectorAll('.look-layout input[type="range"]')].find(r => r.id.replace(/^look\d+-/, '') === key);
            if (!el) return false;
            el.value = String(value);
            el.dispatchEvent(new Event('input', { bubbles: true }));
            return true;
        }
        """;

    private const string SetColourScript = """
        ([key, value]) => {
            const el = [...document.querySelectorAll('.look-layout input[type="color"]')].find(r => r.id.replace(/^look\d+-/, '') === key);
            if (!el) return false;
            el.value = value;
            el.dispatchEvent(new Event('input', { bubbles: true }));
            return true;
        }
        """;

    private const string ColourIsScript = """
        ([key, value]) => {
            const el = [...document.querySelectorAll('.look-layout input[type="color"]')].find(r => r.id.replace(/^look\d+-/, '') === key);
            return !!el && el.value.toLowerCase() === value && (el.closest('.look-field')?.querySelector('.look-hex')?.textContent || '').trim().toLowerCase() === value;
        }
        """;

    /// <summary>Picks a different choice in a list than the one it has, and says which.</summary>
    private const string ChangeChoiceScript = """
        key => {
            const el = [...document.querySelectorAll('.look-layout select')].find(s => s.id.replace(/^look\d+-/, '') === key);
            if (!el) return null;
            const other = [...el.options].find(o => o.value !== el.value);
            if (!other) return null;
            el.value = other.value;
            el.dispatchEvent(new Event('change', { bubbles: true }));
            return other.value;
        }
        """;

    private const string SetChoiceScript = """
        ([key, value]) => {
            const el = [...document.querySelectorAll('.look-layout select')].find(s => s.id.replace(/^look\d+-/, '') === key);
            if (!el) return false;
            el.value = value;
            el.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
        }
        """;

    private const string ChoiceIsScript = """
        ([key, value]) => {
            const el = [...document.querySelectorAll('.look-layout select')].find(s => s.id.replace(/^look\d+-/, '') === key);
            return !!el && el.value === value;
        }
        """;

    private const string WhoHintIsScript = """
        text => [...document.querySelectorAll('.look-layout .look-field .ss-field-hint')].some(el => (el.textContent || '').trim() === text)
        """;

    private const string FeatureIsScript = """
        ([label, on]) => {
            const card = [...document.querySelectorAll('.look-layout .look-card')].find(c => (c.querySelector('.look-card-head span')?.textContent || '').trim() === label);
            return !!card && card.getAttribute('data-on') === (on ? 'true' : 'false');
        }
        """;

    private const string ToggleFeatureScript = """
        label => {
            const card = [...document.querySelectorAll('.look-layout .look-card')].find(c => (c.querySelector('.look-card-head span')?.textContent || '').trim() === label);
            const box = card?.querySelector('input[type="checkbox"]');
            if (!box) return false;
            box.click();
            return true;
        }
        """;

    private const string OpenTrackingScript = """
        () => {
            const el = document.querySelector('.look-layout details.look-tracking');
            if (!el) return false;
            el.open = true;
            return true;
        }
        """;

    private const string SetNameScript = """
        value => {
            const el = document.querySelector('.look-layout form.look-name-form input[type="text"]');
            if (!el) return false;
            el.focus();
            el.value = value;
            el.dispatchEvent(new Event('input', { bubbles: true }));
            return true;
        }
        """;

    private const string NameFormIsScript = """
        ([label, value]) => {
            const form = document.querySelector('.look-layout form.look-name-form');
            if (!form) return false;
            return (form.querySelector('label.look-label')?.textContent || '').trim() === label && form.querySelector('input[type="text"]')?.value === value;
        }
        """;

    private const string NameFormGoneScript = """
        () => !document.querySelector('.look-layout form.look-name-form')
        """;

    private const string NameFormNoteIsScript = """
        text => (document.querySelector('.look-layout form.look-name-form p.ss-problem, .look-layout form.look-name-form p.look-note')?.textContent || '').trim() === text
        """;

    private const string OpenMenuScript = """
        label => {
            const el = [...document.querySelectorAll('.look-layout button.look-saved-more')].find(b => b.getAttribute('aria-label') === label);
            if (!el) return false;
            el.click();
            return true;
        }
        """;

    private const string PickMenuItemScript = """
        text => {
            for (const menu of document.querySelectorAll('.ss-menu')) {
                let open = false;
                try { open = menu.matches(':popover-open'); } catch { }
                if (!open) continue;
                for (const el of menu.querySelectorAll('button.ss-menu-item')) {
                    if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== text) continue;
                    el.click();
                    return true;
                }
            }
            return false;
        }
        """;

    private const string MenuOpenScript = """
        () => [...document.querySelectorAll('.ss-menu')].some(el => { try { return el.matches(':popover-open'); } catch { return false; } })
        """;

    private const string CloseMenusScript = """
        () => {
            for (const el of document.querySelectorAll('.ss-menu')) {
                try { if (el.matches(':popover-open')) el.hidePopover(); } catch { }
            }
            return true;
        }
        """;

    /// <summary>Keeps what the preview shows now, small, under a name, so two moments can be compared.</summary>
    private const string CaptureScript = """
        ([name]) => {
            const img = document.querySelector('.look-preview img.live-picture-img');
            if (!img || !img.complete || img.naturalWidth === 0) return false;
            const width = 160;
            const height = Math.max(1, Math.round(img.naturalHeight * width / img.naturalWidth));
            const canvas = document.createElement('canvas');
            canvas.width = width;
            canvas.height = height;
            const context = canvas.getContext('2d', { willReadFrequently: true });
            context.drawImage(img, 0, 0, width, height);
            window.__frames = window.__frames || {};
            window.__frames[name] = { width, height, data: context.getImageData(0, 0, width, height).data };
            return true;
        }
        """;

    /// <summary>The share of pixels that differ by a clear amount between two kept pictures, or -1 when one is missing or they differ in size.</summary>
    private const string DiffScript = """
        ([a, b]) => {
            const x = window.__frames?.[a], y = window.__frames?.[b];
            if (!x || !y || x.width !== y.width || x.height !== y.height) return -1;
            let changed = 0;
            for (let i = 0; i < x.data.length; i += 4) {
                const d = Math.abs(x.data[i] - y.data[i]) + Math.abs(x.data[i + 1] - y.data[i + 1]) + Math.abs(x.data[i + 2] - y.data[i + 2]);
                if (d > 24) changed++;
            }
            return changed / (x.data.length / 4);
        }
        """;

    private const string LayoutScript = """
        () => {
            const box = s => {
                const el = document.querySelector(s);
                if (!el) return null;
                const b = el.getBoundingClientRect();
                return [Math.round(b.left), Math.round(b.top), Math.round(b.width), Math.round(b.height)];
            };
            const dialog = document.querySelector('.effects-dialog');
            return JSON.stringify({ viewport: [innerWidth, innerHeight], side: box('.look-side'), main: box('.look-main'), preview: box('.look-preview'), image: box('.look-preview img'), overflowX: dialog ? dialog.scrollWidth > dialog.clientWidth + 1 : null });
        }
        """;

    /// <summary>The card for one camera: whether its switch is on and not busy, and whether "Adjust…" is there.</summary>
    private const string QuickRowIsScript = """
        ([name, on, adjust]) => {
            for (const li of document.querySelectorAll('section.quick-makeup li.quick-makeup-row')) {
                if ((li.querySelector('.quick-makeup-name')?.textContent || '').trim() !== name) continue;
                const sw = li.querySelector('fluent-switch');
                if (!sw || sw.disabled === true || sw.hasAttribute('disabled')) return false;
                const checked = sw.checked === true || sw.getAttribute('aria-checked') === 'true';
                return checked === on && !!li.querySelector('button.quick-makeup-adjust') === adjust;
            }
            return false;
        }
        """;

    private const string QuickLabelsScript = """
        name => {
            for (const li of document.querySelectorAll('section.quick-makeup li.quick-makeup-row')) {
                if ((li.querySelector('.quick-makeup-name')?.textContent || '').trim() !== name) continue;
                const text = el => (el?.textContent || '').replace(/\s+/g, ' ').trim();
                return text(li.querySelector('fluent-switch')) + '|' + text(li.querySelector('button.quick-makeup-adjust'));
            }
            return '';
        }
        """;

    private const string ClickQuickSwitchScript = """
        name => {
            for (const li of document.querySelectorAll('section.quick-makeup li.quick-makeup-row')) {
                if ((li.querySelector('.quick-makeup-name')?.textContent || '').trim() !== name) continue;
                const sw = li.querySelector('fluent-switch');
                if (!sw || sw.disabled === true) return false;
                sw.click();
                return true;
            }
            return false;
        }
        """;

    private const string ClickQuickAdjustScript = """
        name => {
            for (const li of document.querySelectorAll('section.quick-makeup li.quick-makeup-row')) {
                if ((li.querySelector('.quick-makeup-name')?.textContent || '').trim() !== name) continue;
                const button = li.querySelector('button.quick-makeup-adjust');
                if (!button || button.disabled) return false;
                button.click();
                return true;
            }
            return false;
        }
        """;

    private const string QuickCardTextScript = """
        () => (document.querySelector('section.quick-makeup')?.textContent || '').replace(/\s+/g, ' ').trim()
        """;

    /// <summary>What the Camera switch beside Go live says, once it can be used (empty until then).</summary>
    private const string CameraSwitchStateScript = """
        () => {
            const control = document.querySelector('.camera-live-control');
            const sw = control?.querySelector('fluent-switch');
            return !!sw && !sw.hasAttribute('disabled') ? (control.querySelector('.camera-live-state')?.textContent || '').trim() : '';
        }
        """;

    private const string ClickCameraSwitchScript = """
        () => {
            const sw = document.querySelector('.camera-live-control fluent-switch');
            if (!sw || sw.hasAttribute('disabled')) return false;
            sw.click();
            return true;
        }
        """;

    private string _faceFile = "logo.png";

    protected override string RootPrefix => "ss-look-";

    private static string? FaceImage =>
        Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FACE_IMAGE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    [Fact(Timeout = 900000)]
    public Task TheEditorWorksInTheRealApp() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to try the Makeup and touch-up editor in the real app.", () =>
    {
        WriteSettings();
        if (FaceImage is { } source)
        {
            _faceFile = "face" + Path.GetExtension(source);
            File.Copy(source, Path.Combine(MediaFolder, _faceFile), overwrite: true);
        }

        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, EditorAsync, TestContext.Current.CancellationToken);

    private async Task EditorAsync(CancellationToken ct)
    {
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(90), "the scene to load", ct, FaceItem);
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Said “Not now” to the overlay offer.");
        await WaitQuietlyAsync("() => !!document.querySelector('canvas.live-picture-canvas.has-frame')", TimeSpan.FromSeconds(60), "the live picture", ct);
        await Task.Delay(1500, ct);

        await OpenEffectsAsync(ct);
        await AddMakeupAsync(ct);
        await CheckStartAsync(ct);
        await ShootAsync("look-01-natural", ct, scrollTo: Editor, scrollBlock: "start", settle: PreviewReadyScript, stage: MeasureAsync);
        await CheckPresetsAsync(ct);
        await CheckPreviewShowsMakeupAsync(ct);
        await ShootAsync("look-02-glam", ct, scrollTo: Editor, scrollBlock: "start", settle: PreviewReadyScript);
        await CheckControlsAsync(ct);
        await ShootAsync("look-03-touch-up", ct, scrollTo: TouchUpSection, scrollBlock: "start", sizes: Narrow);
        await ShootAsync("look-04-makeup", ct, scrollTo: MakeupSection, scrollBlock: "start", sizes: Narrow);
        await CheckMyLooksAsync(ct);
        await CheckStartAgainAsync(ct);
        await CheckTrackingAsync(ct);
        await CheckListSwitchAsync(ct);
        await CheckComingBackAsync(ct);

        foreach (var line in AppLogTail(400).Split('\n').Where(l => l.Contains("makeup", StringComparison.OrdinalIgnoreCase))) Log(line.Trim());
        Log("The editor works.");
    }

    [Fact(Timeout = 600000)]
    public Task TheMagicMirrorWindowWorksInTheRealApp() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to try the Magic Mirror window in the real app.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection(withCamera: true).ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, MagicMirrorAsync, TestContext.Current.CancellationToken);

    private async Task MagicMirrorAsync(CancellationToken ct)
    {
        await NavigateAsync("/");
        await TurnCameraOnAsync(ct);
        await WaitForAsync("() => !!document.querySelector('section.quick-makeup')", TimeSpan.FromSeconds(90), "the camera to be in the picture", ct);
        Assert.True(await Page.EvaluateAsync<bool>("""
            label => { const link = [...document.querySelectorAll('nav *')].filter(el => (el.textContent || '').trim() === label).pop(); if (!link) return false; link.click(); return true; }
            """, MagicMirrorWords.SidebarLabel), "The sidebar has no Magic Mirror entry.");

        IPage? mirror = null;
        var watch = Stopwatch.StartNew();
        while (mirror is null && watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            mirror = AllPages.FirstOrDefault(p => !ReferenceEquals(p, Page));
            if (mirror is null) await Task.Delay(250, ct);
        }

        Assert.NotNull(mirror);
        // The page has to be ready before the camera is asked about; it starts with a start button when the camera has no makeup yet.
        await mirror.WaitForFunctionAsync("() => !!document.querySelector('.mirror-body')", null, new PageWaitForFunctionOptions { Timeout = 60000 });
        await mirror.WaitForFunctionAsync("() => [...document.querySelectorAll('fluent-button, button')].some(b => (b.textContent || '').trim() === '" + MagicMirrorWords.StartLabel + "') || !!document.querySelector('.look-layout')", null, new PageWaitForFunctionOptions { Timeout = 60000 });
        if (await mirror.EvaluateAsync<bool>("() => !document.querySelector('.look-layout')"))
        {
            await mirror.EvaluateAsync("label => [...document.querySelectorAll('fluent-button, button')].find(b => (b.textContent || '').trim() === label)?.click()", MagicMirrorWords.StartLabel);
        }

        await mirror.WaitForFunctionAsync("() => !!document.querySelector('.mirror-editor .look-layout')", null, new PageWaitForFunctionOptions { Timeout = 60000 });
        Assert.Equal(1, await mirror.EvaluateAsync<int>("() => document.querySelectorAll('.look-layout').length"));
        Assert.DoesNotContain("OBS", await mirror.EvaluateAsync<string>("() => document.body.innerText"), StringComparison.Ordinal);

        await mirror.Mouse.MoveAsync(300, 300);
        await mirror.Mouse.WheelAsync(0, 600);
        await mirror.WaitForFunctionAsync("() => document.querySelector('.mirror-body').scrollTop > 0", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        await mirror.EvaluateAsync("() => { const body = document.querySelector('.mirror-body'); body.scrollTop = 0; body.focus(); }");
        await mirror.Keyboard.PressAsync("End");
        await mirror.WaitForFunctionAsync("""
            () => {
                const body = document.querySelector('.mirror-body');
                const footer = document.querySelector('.look-footer').getBoundingClientRect();
                const bounds = body.getBoundingClientRect();
                return body.scrollTop > 0 && footer.bottom <= bounds.bottom + 1;
            }
            """, null, new PageWaitForFunctionOptions { Timeout = 10000 });
        await mirror.EvaluateAsync("() => { document.querySelector('.mirror-body').scrollTop = 0; }");

        // The test's camera is a stand-in, so the engine has no real picture to show: either a picture or the plain waiting note is right.
        await mirror.WaitForFunctionAsync("() => !!document.querySelector('.look-preview img.live-picture-img, .look-preview .live-picture-placeholder')", null, new PageWaitForFunctionOptions { Timeout = 60000 });
        Directory.CreateDirectory(ShotsDirectory);
        await mirror.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotsDirectory, "mirror-01-window-1280x820.png") });

        await mirror.EvaluateAsync("""
            () => { const sw = document.querySelector('.mirror-controls fluent-switch'); if (sw) sw.click(); }
            """);
        await mirror.WaitForFunctionAsync("() => !!document.querySelector('.mirror-editor.is-mirrored')", null, new PageWaitForFunctionOptions { Timeout = 10000 });
        await mirror.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotsDirectory, "mirror-02-mirrored-1280x820.png") });
        Log("The Magic Mirror window opens, shows the full editor on one feed, and mirrors only itself.");

        // Undo and Redo: a change made in the mirror is undone there with Ctrl+Z, then redone from the main window's header.
        const string chipOn = "name => [...document.querySelectorAll('.look-chip')].some(c => (c.textContent || '').trim() === name && c.getAttribute('aria-pressed') === 'true')";
        var wait = new PageWaitForFunctionOptions { Timeout = 20000 };
        await mirror.WaitForFunctionAsync(chipOn, "Natural", wait);
        await mirror.EvaluateAsync("name => [...document.querySelectorAll('.look-chip')].find(c => (c.textContent || '').trim() === name)?.click()", "Glam");
        await mirror.WaitForFunctionAsync(chipOn, "Glam", wait);
        await mirror.WaitForFunctionAsync("() => { const b = document.querySelector('[data-testid=undo-button]'); return !!b && !b.disabled; }", null, wait);
        await mirror.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotsDirectory, "mirror-03-undo-redo-1280x820.png") });
        Assert.False(await mirror.EvaluateAsync<bool>("() => document.body.innerText.includes('OBS')"));

        await mirror.Keyboard.PressAsync("Control+z");
        await mirror.WaitForFunctionAsync(chipOn, "Natural", wait);
        await mirror.WaitForFunctionAsync("() => { const b = document.querySelector('[data-testid=redo-button]'); return !!b && !b.disabled; }", null, wait);
        await mirror.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotsDirectory, "mirror-04-undone-1280x820.png") });

        await WaitForAsync("() => { const b = document.querySelector('[data-testid=redo-button]'); return !!b && !b.disabled; }", TimeSpan.FromSeconds(20), "Redo in the main window", ct);
        Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=redo-button]').click(); return true; }"));
        await mirror.WaitForFunctionAsync(chipOn, "Glam", wait);
        Log("Ctrl+Z in the Magic Mirror undid the look, and Redo in the main window brought it back.");
    }

    [Fact(Timeout = 600000)]
    public Task TheSwitchOnGoLiveAndRecordWorksInTheRealApp() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to try the Makeup switch on Go Live and Record in the real app.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection(withCamera: true).ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, QuickSwitchAsync, TestContext.Current.CancellationToken);

    private async Task QuickSwitchAsync(CancellationToken ct)
    {
        await NavigateAsync("/");
        await TurnCameraOnAsync(ct);
        await WaitForAsync("() => !!document.querySelector('section.quick-makeup')", TimeSpan.FromSeconds(90), "the Makeup switch on Go Live (a camera has to be in the picture)", ct);
        Assert.Equal(FaceLookWords.Title, await Page.EvaluateAsync<string>("() => (document.querySelector('section.quick-makeup .quick-makeup-title')?.textContent || '').trim()"));
        await WaitUiAsync(QuickRowIsScript, "the camera's makeup to be off", ct, new object[] { CameraItem, false, false });
        Assert.Equal($"{FaceLookWords.QuickSwitch} ({CameraItem})|", await Page.EvaluateAsync<string>(QuickLabelsScript, CameraItem));
        Assert.DoesNotContain("OBS", await Page.EvaluateAsync<string>(QuickCardTextScript), StringComparison.Ordinal);
        await ShootAsync("quick-01-go-live-off", ct, scrollTo: "section.quick-makeup", scrollBlock: "center");
        Log("Go Live shows the camera with its makeup off.");

        await ClickAsync(ClickQuickSwitchScript, CameraItem, "switch the camera's makeup on");
        await WaitUiAsync(QuickRowIsScript, "the camera's makeup to be on, with “Adjust…”", ct, new object[] { CameraItem, true, true });
        Assert.Equal($"{FaceLookWords.QuickSwitch} ({CameraItem})|{FaceLookWords.QuickAdjust} ({CameraItem})", await Page.EvaluateAsync<string>(QuickLabelsScript, CameraItem));
        await ShootAsync("quick-02-go-live-on", ct, scrollTo: "section.quick-makeup", scrollBlock: "center");
        Log("Switching makeup on made it and turned it on.");

        await ClickAsync(ClickQuickAdjustScript, CameraItem, "open “Adjust…”");
        await WaitUiAsync("() => !!document.querySelector('.look-layout')", "the makeup editor", ct);
        await WaitUiAsync("title => (document.querySelector('#effects-editor-title')?.textContent || '').trim() === title", "the editor's heading", ct, $"Settings for “{FaceLookWords.Title}”");
        await WaitUiAsync(ChipIsScript, "Natural to be the look in use", ct, new object[] { "Natural", "true" });
        await ShootAsync("quick-03-adjust", ct, scrollTo: Editor, scrollBlock: "start", sizes: Narrow);
        await CloseDialogAsync(ct);
        await WaitUiAsync(QuickRowIsScript, "the makeup to still be on after Adjust", ct, new object[] { CameraItem, true, true });
        Log("“Adjust…” opens the makeup editor with Natural.");

        await ClickAsync(ClickQuickAdjustScript, CameraItem, "open “Adjust…” again");
        await WaitUiAsync(CompareIsScript, "“Adjust…” to open with the makeup on", ct, FaceLookWords.CompareOff);
        await ClickEditorButtonAsync(FaceLookWords.CompareOff);
        await WaitUiAsync(CompareIsScript, "the picture without makeup", ct, FaceLookWords.CompareOn);
        await CloseDialogAsync(ct);
        await WaitUiAsync(QuickRowIsScript, "the makeup to be on again after closing while shown without", ct, new object[] { CameraItem, true, true });
        Log("Closing “Adjust…” while the picture is shown without makeup puts the makeup back, and the switch says so.");

        await ClickAsync(ClickQuickSwitchScript, CameraItem, "switch the camera's makeup off");
        await WaitUiAsync(QuickRowIsScript, "the makeup to be off but kept", ct, new object[] { CameraItem, false, true });

        await NavigateAsync("/record");
        await WaitForAsync("() => !!document.querySelector('section.quick-makeup')", TimeSpan.FromSeconds(60), "the Makeup switch on Record", ct);
        await WaitUiAsync(QuickRowIsScript, "Record to show the makeup off but kept", ct, new object[] { CameraItem, false, true });
        await ShootAsync("quick-04-record-off", ct, scrollTo: "section.quick-makeup", scrollBlock: "center");
        await ClickAsync(ClickQuickSwitchScript, CameraItem, "switch the camera's makeup back on from Record");
        await WaitUiAsync(QuickRowIsScript, "the makeup to be on again", ct, new object[] { CameraItem, true, true });
        Assert.DoesNotContain("OBS", await Page.EvaluateAsync<string>(QuickCardTextScript), StringComparison.Ordinal);
        Log("Record shares the same switch.");

        await NavigateAsync("/");
        await WaitUiAsync(QuickRowIsScript, "Go Live to show the makeup on", ct, new object[] { CameraItem, true, true });
        foreach (var line in AppLogTail(400).Split('\n').Where(l => l.Contains("makeup", StringComparison.OrdinalIgnoreCase))) Log(line.Trim());
        Log("The switch works on Go Live and Record.");
    }

    private async Task OpenEffectsAsync(CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, FaceItem), "Couldn't select the face picture.");
        await WaitForAsync(ItemSelectedScript, TimeSpan.FromSeconds(15), "the face picture to be selected", ct, FaceItem);
        Assert.True(await Page.EvaluateAsync<bool>(ClickItemActionScript, new object?[] { FaceItem, "Effects" }), "Couldn't open Effects.");
        await WaitForAsync("() => !!document.querySelector('#effects-video-title')", TimeSpan.FromSeconds(30), "the Effects window", ct);
    }

    private async Task AddMakeupAsync(CancellationToken ct)
    {
        var button = "Add " + FaceLookWords.Title;
        await WaitForAsync(AddButtonScript, TimeSpan.FromSeconds(30), $"“{button}” (the engine may not list the effect)", ct, button);
        await ClickAsync(ClickButtonScript, new object?[] { ".effects-add", button, false }, $"click “{button}”");
        await WaitUiAsync("() => !!document.querySelector('.look-layout')", "the makeup editor", ct);
        await WaitUiAsync("title => (document.querySelector('#effects-editor-title')?.textContent || '').trim() === title", "the editor's heading", ct, $"Settings for “{FaceLookWords.Title}”");
        Assert.False(await Page.EvaluateAsync<bool>(AddButtonScript, button), "A second Makeup and touch-up was offered.");
    }

    private async Task CheckStartAsync(CancellationToken ct)
    {
        await WaitUiAsync(ChipIsScript, "Natural to be the look in use", ct, new object[] { "Natural", "true" });
        Assert.Equal(string.Join('|', FaceLookPresets.All.Select(p => p.Name)), await Page.EvaluateAsync<string>(PresetNamesScript));
        Assert.NotEqual("Nothing is switched on yet.", await Page.EvaluateAsync<string>(SummaryScript));
        await WaitUiAsync(NoProblemScript, "no problem to be shown", ct);
        Log("The editor opened with Natural.");
    }

    private async Task CheckPresetsAsync(CancellationToken ct)
    {
        await UseChipAsync("Glam", ct);
        await WaitUiAsync(ChipIsScript, "Natural to stop being in use", ct, new object[] { "Natural", "false" });
        await WaitUiAsync(FeedbackIsScript, "the message about Glam", ct, FaceLookWords.Used("Glam"));
        await ClickUndoAsync(ct);
        await WaitUiAsync(ChipIsScript, "Undo to put Natural back", ct, new object[] { "Natural", "true" });
        await UseChipAsync("Glam", ct);
        Log("Ready-made looks and Undo work.");
    }

    private async Task CheckPreviewShowsMakeupAsync(CancellationToken ct)
    {
        var real = FaceImage is not null;
        await WaitUiAsync(PreviewReadyScript, "the preview picture", ct);
        await ClickEditorButtonAsync(FaceLookWords.CompareOff);
        await WaitUiAsync(CompareIsScript, "the picture without makeup", ct, FaceLookWords.CompareOn);
        await Task.Delay(2500, ct);
        Assert.True(await Page.EvaluateAsync<bool>(CaptureScript, new object[] { "plain" }), "Couldn't read the preview without makeup.");
        await ClickEditorButtonAsync(FaceLookWords.CompareOn);
        await WaitUiAsync(CompareIsScript, "the picture with makeup again", ct, FaceLookWords.CompareOff);

        var watch = Stopwatch.StartNew();
        var changed = -1.0;
        while (watch.Elapsed < TimeSpan.FromSeconds(real ? 40 : 6))
        {
            await Task.Delay(800, ct);
            if (!await Page.EvaluateAsync<bool>(CaptureScript, new object[] { "look" })) continue;
            changed = await Page.EvaluateAsync<double>(DiffScript, new object[] { "plain", "look" });
            if (real && changed >= MinChanged) break;
        }

        Log($"With Glam on, {changed.ToString("P2", CultureInfo.InvariantCulture)} of the preview's pixels changed ({(real ? "a real face" : "no face in the picture")}).");
        if (real)
        {
            Assert.True(changed >= MinChanged, $"The preview didn't change with Glam on ({changed.ToString("P2", CultureInfo.InvariantCulture)} of its pixels differ).");
        }
        else
        {
            Assert.InRange(changed, 0, 0.01);
        }
    }

    private async Task CheckControlsAsync(CancellationToken ct)
    {
        await SetRangeAsync("strength", 60);
        await WaitValueAsync("strength", "60%", ct);
        await WaitUiAsync(NoChipPressedScript, "no ready-made look to be in use any more", ct);
        await WaitUiAsync(FeedbackIsScript, "the old message to go", ct, "");
        await WaitUiAsync(NoProblemScript, "no problem to be shown", ct);

        await EnsureFeatureAsync("Lipstick", true, ct);
        await EnsureFeatureAsync("Lipstick", false, ct);
        await EnsureFeatureAsync("Lipstick", true, ct);

        await ClickAsync(SetColourScript, new object[] { "lips-color", "#2060c0" }, "change the lipstick colour");
        await WaitUiAsync(ColourIsScript, "the lipstick colour to change", ct, new object[] { "lips-color", "#2060c0" });
        var finish = await Page.EvaluateAsync<string?>(ChangeChoiceScript, "lips-finish");
        Assert.False(string.IsNullOrEmpty(finish), "Couldn't change the lipstick finish.");
        await WaitUiAsync(ChoiceIsScript, "the lipstick finish to change", ct, new object[] { "lips-finish", finish! });

        await EnsureFeatureAsync("Skin warmth", true, ct);
        await SetRangeAsync("warmth-amount", -30);
        await WaitValueAsync("warmth-amount", "Cooler 30%", ct);
        await WaitUiAsync(NoProblemScript, "no problem to be shown", ct);
        Log("Sliders, tick boxes, colours and choices work.");
    }

    private async Task CheckMyLooksAsync(CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(ChipGoneScript, FirstName), "A look was saved before any was.");

        await ClickEditorButtonAsync(FaceLookWords.SaveButton);
        await WaitUiAsync(NameFormIsScript, "the box to name the look in, starting with the look she's on", ct, new object[] { "Name for this look", "Glam" });
        await SetNameAsync("");
        await ClickNameFormButtonAsync("Save");
        await WaitUiAsync(NameFormNoteIsScript, "the message that a look needs a name", ct, FaceLookWords.NeedsName);
        await SetNameAsync(FirstName);
        await WaitUiAsync(NameFormNoteIsScript, "the message to go once she types", ct, "");
        await ShootAsync("look-05-name-form", ct, scrollTo: ".look-name-form", sizes: Narrow);
        await ClickNameFormButtonAsync("Save");
        await WaitUiAsync(FeedbackIsScript, "the message that the look was saved", ct, FaceLookWords.Saved(FirstName));
        await WaitUiAsync(NameFormGoneScript, "the name box to close", ct);
        await WaitUiAsync(ChipIsScript, "the saved look to be in use", ct, new object[] { FirstName, "true" });

        await ShootAsync("look-06-menu", ct, scrollTo: ".look-saved", sizes: Narrow, stage: async () =>
        {
            await Page.EvaluateAsync<bool>(CloseMenusScript);
            await OpenMenuAsync(FirstName, ct);
            await Task.Delay(400, ct);
        });
        await Page.EvaluateAsync<bool>(CloseMenusScript);
        await WaitUiAsync("() => !(" + MenuOpenScript + ")()", "the menu to close", ct);

        var session = await EmulateAsync(1280, 800, ct);
        try
        {
            await OpenMenuAsync(FirstName, ct);
            await Page.Keyboard.PressAsync("Escape");
            await WaitUiAsync("() => !(" + MenuOpenScript + ")()", "Esc to close the menu", ct);
            await Task.Delay(1200, ct);
            Assert.True(await Page.EvaluateAsync<bool>(StillOpenScript), "Esc closed the Effects window as well as the menu.");
            Log("Esc closes the look's menu and leaves the Effects window open.");

            await OpenMenuAsync(FirstName, ct);
            await PickMenuItemAsync("Rename…");
            await WaitUiAsync(NameFormIsScript, "the box to type the new name in", ct, new object[] { "New name", FirstName });
            await SetNameAsync(SecondName);
            await Page.Keyboard.PressAsync("Enter");
            await WaitUiAsync(FeedbackIsScript, "the message that the look was renamed", ct, FaceLookWords.Renamed(SecondName));
            await WaitUiAsync(ChipIsScript, "the renamed look", ct, new object[] { SecondName, "true" });
            await WaitUiAsync(ChipGoneScript, "the old name to go", ct, FirstName);
            await WaitUiAsync(NameFormGoneScript, "the name box to close", ct);
        }
        finally
        {
            await StopEmulatingAsync(session);
        }

        await UseChipAsync("Natural", ct);
        await WaitUiAsync(ChipIsScript, "the saved look to stop being in use", ct, new object[] { SecondName, "false" });
        await OpenMenuAsync(SecondName, ct);
        await PickMenuItemAsync("Use it");
        await WaitUiAsync(ChipIsScript, "the saved look to be in use again", ct, new object[] { SecondName, "true" });
        await WaitUiAsync(FeedbackIsScript, "the message about using it", ct, FaceLookWords.Used(SecondName));

        await ClickEditorButtonAsync(FaceLookWords.SaveButton);
        await WaitUiAsync(NameFormIsScript, "the box to name the look in, starting with the saved look she's on", ct, new object[] { "Name for this look", SecondName });
        await SetNameAsync(SecondName);
        await WaitUiAsync(NameFormNoteIsScript, "the note that this would replace the look", ct, FaceLookWords.WillReplace(SecondName));
        await ClickNameFormButtonAsync("Cancel");
        await WaitUiAsync(NameFormGoneScript, "the name box to close", ct);

        await OpenMenuAsync(SecondName, ct);
        await PickMenuItemAsync("Delete");
        await WaitUiAsync(ChipGoneScript, "the look to be deleted", ct, SecondName);
        await WaitUiAsync(FeedbackIsScript, "the message about deleting it", ct, FaceLookWords.Deleted(SecondName));
        await ClickUndoAsync(ct);
        await WaitUiAsync("name => !(" + ChipGoneScript + ")(name)", "Undo to bring the look back", ct, SecondName);
        await WaitUiAsync(NoProblemScript, "no problem to be shown", ct);
        Log("Saving, renaming, using and deleting looks work.");
    }

    private async Task CheckStartAgainAsync(CancellationToken ct)
    {
        await ClickEditorButtonAsync(FaceLookWords.ResetButton);
        await WaitUiAsync(ChipIsScript, "Natural to be in use", ct, new object[] { "Natural", "true" });
        await WaitUiAsync(FeedbackIsScript, "the message about starting again", ct, FaceLookWords.StartedAgain);

        await ClickEditorButtonAsync(FaceLookWords.SwitchOffButton);
        await WaitUiAsync(SummaryIsScript, "nothing to be switched on", ct, "Nothing is switched on yet.");
        await WaitUiAsync(FeedbackIsScript, "the message about switching everything off", ct, FaceLookWords.SwitchedOff);
        await ClickUndoAsync(ct);
        await WaitUiAsync(ChipIsScript, "Undo to put Natural back", ct, new object[] { "Natural", "true" });
        Log("Start again and Switch everything off work.");
    }

    private async Task CheckTrackingAsync(CancellationToken ct)
    {
        await ClickAsync(OpenTrackingScript, null, "open “Following your face”");
        await SetRangeAsync("rate", 8);
        await WaitValueAsync("rate", FaceLookWords.RateText(8), ct);
        await SetRangeAsync("steady", 80);
        await WaitValueAsync("steady", FaceLookWords.SteadyText(0.8), ct);
        await ShootAsync("look-07-tracking", ct, scrollTo: ".look-tracking", sizes: Narrow);

        await ClickAsync(SetChoiceScript, new object[] { "who", nameof(FaceLookWho.Main) }, "choose who gets makeup");
        await WaitUiAsync(WhoHintIsScript, "the note about the main face", ct, FaceLookWords.WhoHint(FaceLookWho.Main));
        await WaitUiAsync(NoProblemScript, "no problem to be shown", ct);
        Log("Tracking and “Who gets makeup” work.");
    }

    private async Task CheckListSwitchAsync(CancellationToken ct)
    {
        var name = FaceLookWords.Title;
        await WaitUiAsync(ListSwitchIsScript, "the effect to be on in the list", ct, new object[] { name, "On" });

        await ClickEditorButtonAsync(FaceLookWords.CompareOff);
        await WaitUiAsync(CompareIsScript, "the picture without makeup", ct, FaceLookWords.CompareOn);
        await WaitUiAsync(ListSwitchIsScript, "the list to show the effect off while comparing", ct, new object[] { name, "Off" });

        await ClickAsync(ClickListSwitchScript, name, "switch the effect on in the list");
        await WaitUiAsync(ListSwitchIsScript, "the list to show the effect on", ct, new object[] { name, "On" });
        await WaitUiAsync(CompareIsScript, "the editor to follow the list and offer “Show without” again", ct, FaceLookWords.CompareOff);

        await ClickAsync(ClickListSwitchScript, name, "switch the effect off in the list");
        await WaitUiAsync(ListSwitchIsScript, "the list to show the effect off", ct, new object[] { name, "Off" });
        await WaitUiAsync(SwitchedOffNoteIsScript, "the editor to say the effect is switched off in the list", ct, FaceLookWords.SwitchedOffInList);

        await CloseDialogAsync(ct);
        await OpenEffectsAsync(ct);
        await WaitUiAsync("() => !!document.querySelector('.look-layout')", "the makeup editor again", ct);
        await WaitUiAsync(ListSwitchIsScript, "the effect to still be off after closing", ct, new object[] { name, "Off" });
        await WaitUiAsync(SwitchedOffNoteIsScript, "the editor to still say the effect is switched off", ct, FaceLookWords.SwitchedOffInList);

        await ClickAsync(ClickListSwitchScript, name, "switch the effect back on in the list");
        await WaitUiAsync(ListSwitchIsScript, "the list to show the effect on again", ct, new object[] { name, "On" });
        await WaitUiAsync(CompareIsScript, "the editor to follow the list and offer “Show without” again", ct, FaceLookWords.CompareOff);
        Log("The editor follows the On and Off switch in the list, and closing doesn't undo a switch made there.");
    }

    private async Task CheckComingBackAsync(CancellationToken ct)
    {
        await SetRangeAsync("strength", 35);
        await WaitValueAsync("strength", "35%", ct);
        await Task.Delay(1000, ct);
        await CloseDialogAsync(ct);

        await OpenEffectsAsync(ct);
        await WaitUiAsync("() => !!document.querySelector('.look-layout')", "the makeup editor again", ct);
        await WaitValueAsync("strength", "35%", ct);
        await WaitValueAsync("rate", FaceLookWords.RateText(8), ct);
        await WaitValueAsync("steady", FaceLookWords.SteadyText(0.8), ct);
        await WaitUiAsync(ChoiceIsScript, "“Who gets makeup” to be as she left it", ct, new object[] { "who", nameof(FaceLookWho.Main) });
        await WaitUiAsync("name => !(" + ChipGoneScript + ")(name)", "her saved look to still be there", ct, SecondName);
        Assert.False(await Page.EvaluateAsync<bool>(AddButtonScript, "Add " + FaceLookWords.Title), "A second Makeup and touch-up was offered.");
        await ShootAsync("look-08-back-again", ct, scrollTo: Editor, scrollBlock: "start", settle: PreviewReadyScript, sizes: Narrow);
        await CloseDialogAsync(ct);
        Log("Everything is as she left it after closing and opening Effects.");
    }

    private Task WaitUiAsync(string expression, string what, CancellationToken ct, object? arg = null) =>
        WaitForAsync(expression, TimeSpan.FromSeconds(20), what, ct, arg);

    /// <summary>Every camera starts off when the engine connects, so she turns hers on with the Camera switch on Go Live.</summary>
    private async Task TurnCameraOnAsync(CancellationToken ct)
    {
        await WaitForAsync("() => (" + CameraSwitchStateScript + ")() !== ''", TimeSpan.FromSeconds(90), "the Camera switch on Go Live", ct);
        var state = await Page.EvaluateAsync<string>(CameraSwitchStateScript);
        Assert.StartsWith("Off in ", state, StringComparison.Ordinal);
        Assert.False(await Page.EvaluateAsync<bool>("() => !!document.querySelector('section.quick-makeup')"), "The Makeup switch showed while the camera was off.");
        await ClickAsync(ClickCameraSwitchScript, null, "turn the camera on");
        await WaitForAsync("() => (" + CameraSwitchStateScript + ")().startsWith('On in ')", TimeSpan.FromSeconds(30), "the camera to be on", ct);
    }

    private async Task ClickAsync(string script, object? arg, string what) =>
        Assert.True(await Page.EvaluateAsync<bool>(script, arg), $"Couldn't {what}.");

    private Task ClickEditorButtonAsync(string text) =>
        ClickAsync(ClickButtonScript, new object?[] { Editor, text, false }, $"click “{text}”");

    /// <summary>The Undo button at the top of the window: the one history for the whole app.</summary>
    private async Task ClickUndoAsync(CancellationToken ct)
    {
        await WaitUiAsync("() => { const b = document.querySelector('[data-testid=undo-button]'); return !!b && !b.disabled; }", "Undo to be ready", ct);
        await ClickAsync("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }", null, "click Undo at the top");
    }

    private Task ClickNameFormButtonAsync(string text) =>
        ClickAsync(ClickButtonScript, new object?[] { ".look-name-form", text, false }, $"click “{text}” in the name box");

    private async Task UseChipAsync(string name, CancellationToken ct)
    {
        await ClickAsync(ClickChipScript, name, $"pick “{name}”");
        await WaitUiAsync(ChipIsScript, $"“{name}” to be the look in use", ct, new object[] { name, "true" });
    }

    private Task SetRangeAsync(string key, int value) =>
        ClickAsync(SetRangeScript, new object[] { key, value }, $"move the “{key}” slider");

    private Task WaitValueAsync(string key, string text, CancellationToken ct) =>
        WaitUiAsync(FieldValueIsScript, $"the “{key}” slider to read {text}", ct, new object[] { key, text });

    private Task SetNameAsync(string value) =>
        ClickAsync(SetNameScript, value, "type a name");

    private async Task EnsureFeatureAsync(string label, bool on, CancellationToken ct)
    {
        if (!await Page.EvaluateAsync<bool>(FeatureIsScript, new object[] { label, on }))
        {
            await ClickAsync(ToggleFeatureScript, label, $"switch “{label}” {(on ? "on" : "off")}");
        }

        await WaitUiAsync(FeatureIsScript, $"“{label}” to be {(on ? "on" : "off")}", ct, new object[] { label, on });
    }

    private async Task OpenMenuAsync(string look, CancellationToken ct)
    {
        await ClickAsync(OpenMenuScript, $"More for “{look}”", $"open the menu for “{look}”");
        await WaitUiAsync(MenuOpenScript, $"the menu for “{look}”", ct);
    }

    private Task PickMenuItemAsync(string text) =>
        ClickAsync(PickMenuItemScript, text, $"pick “{text}” in the menu");

    private async Task MeasureAsync() => Log("Layout: " + await Page.EvaluateAsync<string>(LayoutScript));

    private JsonObject Collection(bool withCamera = false)
    {
        static JsonObject Item(string source, int id) => new()
        {
            ["name"] = source,
            ["id"] = id,
            ["visible"] = true,
            ["locked"] = false,
            ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
            ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
            ["rot"] = 0.0,
            ["align"] = 5,
            ["bounds_type"] = 0,
            ["bounds_align"] = 0,
            ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        };

        static JsonObject Source(string id, string versionedId, string name, JsonObject settings) => new()
        {
            ["id"] = id,
            ["versioned_id"] = versionedId,
            ["name"] = name,
            ["enabled"] = true,
            ["settings"] = settings,
        };

        static JsonObject Scene(string name, params JsonObject[] items) =>
            Source("scene", "scene", name, new JsonObject { ["id_counter"] = items.Length, ["custom_size"] = false, ["items"] = new JsonArray(items) });

        // The picture is scaled down to fit inside the 1920x1080 picture, whatever its size.
        var face = Item(FaceItem, 2);
        face["bounds_type"] = 2;
        face["bounds"] = new JsonObject { ["x"] = 1920.0, ["y"] = 1080.0 };

        var items = new List<JsonObject> { Item("Background", 1), face };
        var sources = new JsonArray(
            Source("color_source", "color_source_v3", "Background", new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 }),
            Source("image_source", "image_source", FaceItem, new JsonObject { ["file"] = Path.Combine(MediaFolder, _faceFile) }));
        if (withCamera)
        {
            // The engine's camera plugin is stubbed (see StudioAppTestBase), so this camera never shows a picture; it only has to be in the scene.
            sources.Add(Source("dshow_input", "dshow_input", CameraItem, new JsonObject { ["video_device_id"] = "FakeWebcamDevice://webcam" }));
            items.Add(Item(CameraItem, 3));
        }

        sources.Add(Scene("Just chatting", [.. items]));
        return new JsonObject
        {
            ["name"] = "Makeup",
            ["current_scene"] = "Just chatting",
            ["current_program_scene"] = "Just chatting",
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Just chatting" }),
            ["groups"] = new JsonArray(),
            ["sources"] = sources,
        };
    }
}
