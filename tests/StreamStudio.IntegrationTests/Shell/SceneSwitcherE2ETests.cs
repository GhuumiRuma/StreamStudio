using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using StreamStudio.Core.Settings;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Choosing scenes in the real, built app (opt-in, see <see cref="StudioAppTestBase"/>), with three scenes and a "Shorts"
/// group. Tiles control output on Studio and Go Live, while Edit selects an off-air scene. Pictures go to STREAMSTUDIO_SHOTS_DIR.
/// </summary>
public sealed class SceneSwitcherE2ETests : StudioAppTestBase
{
    private const string Chatting = "Just chatting";
    private const string Gaming = "Gaming";
    private const string Break = "Be right back";
    private const string Shorts = "Shorts";
    private const string Show = "Show to viewers";
    private const string StudioSwitcher = ".scene-switcher:not(.is-compact)";
    private const string GoLiveSwitcher = ".scene-switcher.is-compact";

    /// <summary>What a scene switcher shows, as JSON, or '' when it isn't on the page.</summary>
    private const string ViewScript = """
        root => {
            const switcher = document.querySelector(root);
            if (!switcher) return '';
            const text = el => (el?.textContent || '').replace(/\s+/g, ' ').trim();
            const bar = switcher.querySelector('.scene-actions');
            return JSON.stringify({
                tiles: [...switcher.querySelectorAll('li.scene-tile')].map(li => ({
                    name: text(li.querySelector('.scene-tile-name')),
                    program: li.classList.contains('is-program'),
                    selected: li.classList.contains('is-selected'),
                    pressed: li.querySelector('button.scene-tile-main')?.getAttribute('aria-pressed') || '',
                    status: text(li.querySelector('.scene-tile-status')),
                    tag: text(li.querySelector('.scene-tile-selected')),
                    check: !!li.querySelector('.scene-tile-check'),
                })),
                group: text(switcher.querySelector('.scene-groups button.scene-group-chip[aria-pressed="true"]')),
                empty: text(switcher.querySelector(':scope > p.ss-muted')),
                bar: bar ? text(bar.querySelector('.scene-actions-label')) : null,
                chip: text(bar?.querySelector('.scene-actions-head .ss-chip')),
                buttons: bar ? [...bar.querySelectorAll('.scene-actions-buttons fluent-button')].filter(b => !b.hasAttribute('disabled')).map(text) : [],
                hint: text(bar?.querySelector('.scene-actions-hint')),
                groups: bar ? [...bar.querySelectorAll('.scene-actions-groups label.ss-check')].map(label => ({ name: text(label), ticked: !!label.querySelector('input[type=checkbox]')?.checked })) : [],
                heading: text(document.querySelector('.studio-picture h2.live-picture-title')),
            });
        }
        """;

    /// <summary>
    /// Where to click a scene's tile (its middle, once it's scrolled into view), or null while it can't be clicked there:
    /// not on the page, switching, or under something else.
    /// </summary>
    private const string TilePointScript = """
        ([root, name]) => {
            const tile = [...document.querySelectorAll(root + ' li.scene-tile')].find(li => (li.querySelector('.scene-tile-name')?.textContent || '').trim() === name);
            const button = tile?.querySelector('button.scene-tile-main');
            if (!button || button.disabled) return null;
            button.scrollIntoView({ block: 'center', behavior: 'instant' });
            const box = button.getBoundingClientRect();
            const x = box.left + box.width / 2, y = box.top + box.height / 2;
            return box.width > 0 && box.height > 0 && button.contains(document.elementFromPoint(x, y)) ? [x, y] : null;
        }
        """;

    /// <summary>Ticks or unticks a group in the selected scene's bar: false when it isn't there or is already that way.</summary>
    private const string TickGroupScript = """
        ([name, ticked]) => {
            for (const label of document.querySelectorAll('.scene-actions-groups label.ss-check')) {
                if ((label.textContent || '').replace(/\s+/g, ' ').trim() !== name) continue;
                const input = label.querySelector('input[type=checkbox]');
                if (!input || input.checked === ticked) return false;
                input.click();
                return true;
            }
            return false;
        }
        """;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    protected override string RootPrefix => "ss0150-scenes-e2e-";

    [Fact(Timeout = 600000)]
    public Task Tiles_toggle_output_and_edit_prepares_scenes_off_air() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test choosing scenes in the real app.", () =>
    {
        WriteSettings(s => s.SceneGroups.Add(new SceneGroup { Name = Shorts, Scenes = [Break] }));
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, async ct =>
    {
        // At first the selection follows the scene viewers see, so the bar has nothing to show.
        await NavigateAsync("/studio");
        await WaitForViewAsync(StudioSwitcher, v => v.Tiles.Length == 3 && v.Bar is not null, "the three scenes on the Studio page", ct, TimeSpan.FromSeconds(120));
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false }))
        {
            await WaitForAsync("() => !document.querySelector('.studio-overlay-offer')", TimeSpan.FromSeconds(10), "the overlay offer to go", ct);
            Log("Said “Not now” to the overlay offer.");
        }

        var view = await WaitForViewAsync(StudioSwitcher, v => Showing(v, Chatting) && Selects(v, Chatting) && v.Heading == "What viewers see", "“Just chatting” to be showing and selected", ct);
        Assert.Equal("Showing", view.Chip);
        Assert.Equal(["Rename", "Duplicate"], view.Buttons);
        Assert.True(view.Hint.Length > 0, "The bar should say why the scene viewers see can't be deleted.");
        Assert.Equal([new GroupBox(Shorts, false)], view.Groups);
        Log("“Just chatting” is showing and selected, with no “Show to viewers”.");

        // Edit selects "Gaming" without changing output.
        await EditTileAsync(Gaming);
        await WaitForViewAsync(StudioSwitcher, v => Selects(v, Gaming), "Edit to select “Gaming”", ct);
        await Task.Delay(2000, ct);
        var (selected, json) = await ReadViewAsync(StudioSwitcher);
        Assert.True(Showing(selected, Chatting), $"One click on “Gaming” on the Studio page changed the scene viewers see. The scenes: {json}");
        Assert.True(Selects(selected, Gaming), $"“Gaming” should still be selected. The scenes: {json}");
        Assert.Equal("", selected.Chip);
        Assert.Equal([Show, "Rename", "Duplicate", "Delete"], selected.Buttons);
        Assert.Equal("", selected.Hint);
        Assert.Equal("Editing “Gaming”", selected.Heading);
        Log("One click selected “Gaming” without showing it: viewers still see “Just chatting”.");
        await ShootAsync("scenes-01-selected", ct, scrollTo: StudioSwitcher);

        // A click on the scene viewers see makes the selection follow it again.
        await EditTileAsync(Chatting);
        view = await WaitForViewAsync(StudioSwitcher, v => Showing(v, Chatting) && Selects(v, Chatting) && v.Heading == "What viewers see", "a click on “Just chatting” to follow what viewers see", ct);
        Assert.DoesNotContain(Show, view.Buttons);
        Log("A click on “Just chatting”, which viewers see, made the selection follow it again.");

        // "Show to viewers" shows the selected scene, which stays selected.
        await EditTileAsync(Gaming);
        await WaitForViewAsync(StudioSwitcher, v => Showing(v, Chatting) && Selects(v, Gaming) && v.Buttons.Contains(Show), "“Gaming” to be selected again", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".scene-actions", Show, false }), "Couldn't press “Show to viewers”.");
        view = await WaitForViewAsync(StudioSwitcher, v => Showing(v, Gaming) && Selects(v, Gaming) && v.Heading == "What viewers see", "“Show to viewers” to show “Gaming”", ct);
        Assert.Equal("Showing", view.Chip);
        Assert.DoesNotContain(Show, view.Buttons);
        Log("“Show to viewers” showed “Gaming”, which stayed selected.");

        // Unticking the selected scene's only group empties the group, and the bar stays to tick it again.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { StudioSwitcher + " .scene-groups", Shorts, false }), "Couldn't pick the “Shorts” group.");
        await WaitForViewAsync(StudioSwitcher, v => v.Group == Shorts && v.Tiles.Select(t => t.Name).SequenceEqual([Break]), "the “Shorts” group", ct);
        await EditTileAsync(Break);
        await WaitForViewAsync(StudioSwitcher, v => Selects(v, Break) && !v.Tiles[0].Program && v.Buttons.Contains(Show) && v.Groups.SequenceEqual([new GroupBox(Shorts, true)]), "“Be right back” to be selected", ct);
        Assert.True(await Page.EvaluateAsync<bool>(TickGroupScript, new object[] { Shorts, false }), "Couldn't untick “Shorts”.");
        view = await WaitForViewAsync(StudioSwitcher, v => v.Tiles.Length == 0 && v.Empty.Length > 0, "the “Shorts” group to be empty", ct);
        Assert.Equal("“Shorts” has no scenes yet. Pick a scene, then tick this group under “Groups”.", view.Empty);
        Assert.Equal("Selected scene “Be right back”", view.Bar);
        Assert.Contains(Show, view.Buttons);
        Assert.Equal([new GroupBox(Shorts, false)], view.Groups);
        Log("Unticking “Shorts” emptied the group, and “Be right back” kept its bar.");
        await ShootAsync("scenes-02-empty-group", ct, scrollTo: StudioSwitcher);
        Assert.True(await Page.EvaluateAsync<bool>(TickGroupScript, new object[] { Shorts, true }), "Couldn't tick “Shorts” again.");
        await WaitForViewAsync(StudioSwitcher, v => v.Empty.Length == 0 && v.Tiles.Length == 1 && Selects(v, Break) && v.Groups.SequenceEqual([new GroupBox(Shorts, true)]), "“Be right back” to be back in “Shorts”", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { StudioSwitcher + " .scene-groups", "All scenes", false }), "Couldn't pick “All scenes”.");
        await WaitForViewAsync(StudioSwitcher, v => v.Group == "All scenes" && v.Tiles.Length == 3 && Showing(v, Gaming) && Selects(v, Break), "all three scenes", ct);
        Log("Ticking “Shorts” again brought “Be right back” back.");

        // A tile click shows the scene, and another click takes it off output.
        await ClickTileAsync(StudioSwitcher, Break, doubleClick: false, ct);
        view = await WaitForViewAsync(StudioSwitcher, v => Showing(v, Break) && Selects(v, Break) && v.Heading == "What viewers see", "a click to show “Be right back”", ct);
        Assert.DoesNotContain(Show, view.Buttons);
        await ClickTileAsync(StudioSwitcher, Break, doubleClick: false, ct);
        await WaitForViewAsync(StudioSwitcher, v => v.Tiles.Length == 3 && v.Tiles.All(t => !t.Program && t.Pressed == "false") && v.Bar is null, "the blank picture on Studio", ct);
        await ClickTileAsync(StudioSwitcher, Break, doubleClick: false, ct);
        await WaitForViewAsync(StudioSwitcher, v => Showing(v, Break), "“Be right back” to show again", ct);

        // On Go Live one click shows a scene, and there's nothing to select.
        await NavigateAsync("/");
        await WaitForViewAsync(GoLiveSwitcher, v => v.Tiles.Length == 3 && OnAir(v, Break), "the scenes on Go Live", ct, TimeSpan.FromSeconds(60));
        await ClickTileAsync(GoLiveSwitcher, Chatting, doubleClick: false, ct);
        await WaitForViewAsync(GoLiveSwitcher, v => OnAir(v, Chatting), "one click on Go Live to show “Just chatting”", ct);
        await ClickTileAsync(GoLiveSwitcher, Chatting, doubleClick: false, ct);
        await WaitForViewAsync(GoLiveSwitcher, v => v.Tiles.Length == 3 && v.Tiles.All(t => !t.Program && t.Pressed == "false"), "the blank picture on Go Live", ct);
        Log("On Go Live one click showed “Just chatting”.");
    }, TestContext.Current.CancellationToken);

    /// <summary>Only this scene's tile is selected (pressed, with the ring, the check and "Selected"), and the bar is for it.</summary>
    private static bool Selects(SwitcherView view, string name) =>
        view.Bar == $"Selected scene “{name}”"
        && view.Tile(name) is not null
        && view.Tiles.All(t => t.Name == name
            ? t is { Selected: true, Tag: "Selected", Check: true }
            : t is { Selected: false, Tag: "", Check: false });

    private async Task EditTileAsync(string name)
    {
        var clicked = await Page.EvaluateAsync<bool>("""
            ([root, name]) => {
                const tile = [...document.querySelectorAll(root + ' li.scene-tile')].find(li => (li.querySelector('.scene-tile-name')?.textContent || '').trim() === name);
                const button = tile?.querySelector('button.scene-tile-edit');
                if (!button || button.disabled) return false;
                button.click();
                return true;
            }
            """, new object[] { StudioSwitcher, name });
        Assert.True(clicked, $"Couldn't edit “{name}”.");
    }

    /// <summary>Viewers see this scene: only its tile is marked as the one they see and says "Showing".</summary>
    private static bool Showing(SwitcherView view, string name) =>
        view.Tile(name) is not null
        && view.Tiles.All(t => t.Name == name ? t is { Program: true, Status: "Showing" } : t is { Program: false, Status: "" });

    /// <summary>Go Live: viewers see this scene, only its tile is pressed, and nothing is selected.</summary>
    private static bool OnAir(SwitcherView view, string name) =>
        Showing(view, name)
        && view.Bar is null
        && view.Tiles.All(t => t.Pressed == (t.Name == name ? "true" : "false") && t is { Selected: false, Tag: "", Check: false });

    /// <summary>
    /// Clicks a scene's tile with the mouse, or double-clicks it, as she would. The page may draw no frames on the hidden
    /// desktop, so instead of waiting for a frame it clicks once the tile has stayed in the same place for a moment.
    /// </summary>
    private async Task ClickTileAsync(string root, string name, bool doubleClick, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        double[]? last = null;
        while (true)
        {
            var point = await Page.EvaluateAsync<double[]?>(TilePointScript, new object[] { root, name });
            if (point is not null && last is not null && Math.Abs(point[0] - last[0]) < 0.5 && Math.Abs(point[1] - last[1]) < 0.5)
            {
                if (doubleClick) await Page.Mouse.DblClickAsync((float)point[0], (float)point[1]);
                else await Page.Mouse.ClickAsync((float)point[0], (float)point[1]);
                Log($"{(doubleClick ? "Double-clicked" : "Clicked")} “{name}”.");
                return;
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"Couldn't click “{name}”: its tile isn't on the page, keeps moving, or something is on top of it.");
            last = point;
            await Task.Delay(250, ct);
        }
    }

    private async Task<(SwitcherView View, string Json)> ReadViewAsync(string root)
    {
        var json = await Page.EvaluateAsync<string>(ViewScript, root);
        Assert.False(string.IsNullOrEmpty(json), "The scenes aren't on the page.");
        return (JsonSerializer.Deserialize<SwitcherView>(json, Web)!, json);
    }

    private async Task<SwitcherView> WaitForViewAsync(string root, Func<SwitcherView, bool> done, string what, CancellationToken ct, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(20);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            string json;
            try
            {
                json = await Page.EvaluateAsync<string>(ViewScript, root);
                if (!string.IsNullOrEmpty(json) && JsonSerializer.Deserialize<SwitcherView>(json, Web) is { } view && done(view)) return view;
            }
            catch (PlaywrightException ex)
            {
                json = $"(couldn't read the page: {ex.Message})";
            }

            if (watch.Elapsed > limit)
            {
                throw new TimeoutException($"Timed out after {limit.TotalSeconds:0} s waiting for {what}. The scenes: {(string.IsNullOrEmpty(json) ? "not on the page" : json)}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    /// <summary>The engine's scenes: "Just chatting" (the one viewers see), "Gaming" and "Be right back", each a colour.</summary>
    private static JsonObject Collection()
    {
        static JsonObject Colour(string name, long abgr) => new()
        {
            ["id"] = "color_source",
            ["versioned_id"] = "color_source_v3",
            ["name"] = name,
            ["enabled"] = true,
            ["settings"] = new JsonObject { ["color"] = abgr, ["width"] = 1920, ["height"] = 1080 },
        };

        static JsonObject Scene(string name, string source) => new()
        {
            ["id"] = "scene",
            ["versioned_id"] = "scene",
            ["name"] = name,
            ["enabled"] = true,
            ["settings"] = new JsonObject
            {
                ["id_counter"] = 1,
                ["custom_size"] = false,
                ["items"] = new JsonArray(new JsonObject
                {
                    ["name"] = source,
                    ["id"] = 1,
                    ["visible"] = true,
                    ["locked"] = true,
                    ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                    ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
                    ["rot"] = 0.0,
                    ["align"] = 5,
                    ["bounds_type"] = 0,
                    ["bounds_align"] = 0,
                    ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                }),
            },
        };

        return new JsonObject
        {
            ["name"] = "Stream Studio",
            ["current_scene"] = Chatting,
            ["current_program_scene"] = Chatting,
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = Chatting }, new JsonObject { ["name"] = Gaming }, new JsonObject { ["name"] = Break }),
            ["groups"] = new JsonArray(),
            ["sources"] = new JsonArray(
                Colour("Chatting colour", 0xFF401C24L),
                Colour("Gaming colour", 0xFF24401CL),
                Colour("Break colour", 0xFF1C2440L),
                Scene(Chatting, "Chatting colour"),
                Scene(Gaming, "Gaming colour"),
                Scene(Break, "Break colour")),
        };
    }

    private sealed record SwitcherView(TileView[] Tiles, string Group, string Empty, string? Bar, string Chip, string[] Buttons, string Hint, GroupBox[] Groups, string Heading)
    {
        public TileView? Tile(string name) => Tiles.FirstOrDefault(t => t.Name == name);
    }

    private sealed record TileView(string Name, bool Program, bool Selected, string Pressed, string Status, string Tag, bool Check);

    private sealed record GroupBox(string Name, bool Ticked);
}
