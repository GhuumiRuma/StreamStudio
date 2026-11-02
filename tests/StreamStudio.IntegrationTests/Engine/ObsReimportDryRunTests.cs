using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Reimport;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;

namespace StreamStudio.IntegrationTests.Engine;

public sealed class ObsReimportDryRunTests
{
    private const string DryRunVariable = "STREAMSTUDIO_DRYRUN_OBS_DIR";

    [Fact]
    public async Task RealDataDryRunSkipsUnlessFolderIsProvided()
    {
        var source = Environment.GetEnvironmentVariable(DryRunVariable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(source), $"Set {DryRunVariable} to a copied obs-studio folder to run the OBS dry run.");
        var root = NormalizeObsRoot(source!);
        RefuseRealObsFolder(root);
        var copy = Path.Combine(Path.GetTempPath(), "ss040-reimport-dryrun-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(root, copy);
            var report = await DryRunAsync(copy);
            TestContext.Current.TestOutputHelper?.WriteLine(report);
        }
        finally
        {
            DeleteFolder(copy);
        }
    }

    [Fact]
    public async Task SyntheticDryRunPrintsOnlyCountsAndTypes()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss040-reimport-dryrun-synth-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteObsConfig(root, SyntheticCollection());
            var report = await DryRunAsync(root);

            Assert.Contains("Collections found: 1", report, StringComparison.Ordinal);
            Assert.Contains("browser_source=1", report, StringComparison.Ordinal);
            Assert.Contains("color_source_v3=1", report, StringComparison.Ordinal);
            Assert.Contains("chroma_key_filter_v2=1", report, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret Scene", report, StringComparison.Ordinal);
            Assert.DoesNotContain("TokenBrowser", report, StringComparison.Ordinal);
            Assert.DoesNotContain("FAKE0TOKEN0abcdefghijklmnop0123456789", report, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("C:\\", report, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteFolder(root);
        }
    }

    private static Task<string> DryRunAsync(string obsRoot)
    {
        var collections = ObsImportLocator.ListCollections(obsRoot);
        var lines = new List<string> { "OBS bring-over dry run", $"Collections found: {collections.Count}" };
        if (collections.Count == 0)
        {
            return Task.FromResult(string.Join(Environment.NewLine, lines));
        }

        var chosen = collections.First();
        var files = ObsImportLocator.Read(obsRoot, chosen.Path)!;
        var mapped = ObsImportMapper.Map(new ObsImportInput(files.Collection, files.CollectionName, files.BasicIni, files.StreamEncoder, "http://127.0.0.1:19650/overlay?token=dryrun", "Stream Studio Overlay", _ => true));
        var origin = new SceneImportOrigin(SceneImportOriginKind.Obs, files.CollectionPath, files.CollectionName);
        var empty = new JsonObject { ["name"] = "Stream Studio", ["sources"] = new JsonArray() };
        var emptyPlan = SceneImportComparer.Compare(new SceneImportCompareInput(origin, empty, mapped.Collection, new ImportLedger(), DateTimeOffset.UtcNow), mapped.Notes);
        lines.Add("Against empty Stream Studio state:");
        AddChangeCounts(lines, emptyPlan);

        var importedMinusOne = (JsonObject)mapped.Collection.DeepClone();
        RemoveFirstScene(importedMinusOne);
        var ledger = new ImportLedger();
        ledger.Origins[origin.Key] = SceneImportComparer.BuildLedger(origin, importedMinusOne, importedMinusOne);
        var minusOnePlan = SceneImportComparer.Compare(new SceneImportCompareInput(origin, importedMinusOne, mapped.Collection, ledger, DateTimeOffset.UtcNow), mapped.Notes);
        lines.Add("Against already-imported state missing one scene:");
        AddChangeCounts(lines, minusOnePlan);

        lines.Add("Sources by type: " + CountsBySourceKind(mapped.Collection));
        lines.Add("Filters by type: " + CountsByFilterKind(mapped.Collection));
        lines.Add("Unsupported and notes: " + CountsByNoteKind(mapped.Notes));
        lines.AddRange(mapped.Notes.Select(n => n.Kind + ": " + RedactNames(n.Text)).GroupBy(t => t, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => "  " + g.Count().ToString(System.Globalization.CultureInfo.InvariantCulture) + " x " + g.Key));
        return Task.FromResult(string.Join(Environment.NewLine, lines));
    }

    // Notes quote her source names and can mention files, links or devices; the dry run reports only what kind of thing it was.
    private static string RedactNames(string text)
    {
        text = Regex.Replace(text, @"https?://\S+", "<link>", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"[A-Za-z]:\\\S*", "<path>");
        text = Regex.Replace(text, "“[^”]*”", "“…”");
        return Regex.Replace(text, @"\([^)]*\)", "(…)");
    }

    private static void AddChangeCounts(List<string> lines, SceneImportPlan plan)
    {
        (string Prefix, string Label)[] buckets =
        [
            ("new-scene:", "new scenes"),
            ("scene:", "changed scenes"),
            ("rename-scene:", "renamed scenes"),
            ("removed-scene:", "removed scenes"),
            ("source:", "changed sources"),
            ("channel:", "sound channels"),
        ];
        foreach (var (prefix, label) in buckets)
        {
            lines.Add($"  {label}: {plan.Changes.Count(c => c.Id.StartsWith(prefix, StringComparison.Ordinal)).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        }

        lines.Add("  of which conflicts: " + plan.Changes.Count(c => c.IsConflict).ToString(System.Globalization.CultureInfo.InvariantCulture));
        lines.Add("  brought over unless she says no: " + plan.Changes.Count(c => c.DefaultChoice != SceneImportChoiceKind.KeepMine).ToString(System.Globalization.CultureInfo.InvariantCulture));
        lines.Add("  shared devices and left-out mics: " + plan.Changes.Sum(c => CountLines(c.Preview, "Uses your ") + CountLines(c.Preview, "Leaves out ")).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static int CountLines(string text, string start) =>
        text.Split('\n').Count(line => line.TrimStart().StartsWith(start, StringComparison.Ordinal));

    private static string CountsBySourceKind(JsonObject collection) => string.Join(", ", ObsImportMapper.AllSources(collection)
        .Where(s => (string?)s["id"] is not ("scene" or "group"))
        .Select(s => (string?)s["id"] ?? "unknown")
        .GroupBy(k => k, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => g.Key + "=" + g.Count().ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static string CountsByFilterKind(JsonObject collection)
    {
        var filters = new List<string>();
        foreach (var source in ObsImportMapper.AllSources(collection))
        {
            if (source["filters"] is not JsonArray array)
            {
                continue;
            }

            filters.AddRange(array.OfType<JsonObject>().Select(f => (string?)f["id"] ?? (string?)f["kind"] ?? "unknown"));
        }

        return filters.Count == 0 ? "none" : string.Join(", ", filters.GroupBy(k => k, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + "=" + g.Count().ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string CountsByNoteKind(IReadOnlyList<ObsImportNote> notes) => notes.Count == 0
        ? "none"
        : string.Join(", ", notes.GroupBy(n => n.Kind).OrderBy(g => g.Key.ToString(), StringComparer.Ordinal).Select(g => g.Key + "=" + g.Count().ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static void RemoveFirstScene(JsonObject collection)
    {
        if (collection["sources"] is not JsonArray sources)
        {
            return;
        }

        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is JsonObject source && (string?)source["id"] == "scene")
            {
                sources.RemoveAt(i);
                return;
            }
        }
    }

    private static string NormalizeObsRoot(string folder)
    {
        var full = Path.GetFullPath(folder);
        if (Directory.Exists(Path.Combine(full, "basic", "scenes")))
        {
            return full;
        }

        if (string.Equals(Path.GetFileName(full), "scenes", StringComparison.OrdinalIgnoreCase) && Directory.Exists(full))
        {
            return Path.GetFullPath(Path.Combine(full, "..", ".."));
        }

        throw new DirectoryNotFoundException($"{DryRunVariable} must point at an obs-studio folder or its basic\\scenes folder.");
    }

    private static void RefuseRealObsFolder(string folder)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            return;
        }

        var real = Path.GetFullPath(Path.Combine(appData, "obs-studio")).TrimEnd(Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(real, candidate, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to dry-run against the real OBS folder. Point the variable at a copy.");
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        }

        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
        }
    }

    private static void WriteObsConfig(string fakeObs, JsonObject collection)
    {
        Directory.CreateDirectory(Path.Combine(fakeObs, "basic", "scenes"));
        File.WriteAllText(Path.Combine(fakeObs, "global.ini"), "[Basic]\nSceneCollection=Dry\nSceneCollectionFile=Dry\n");
        File.WriteAllText(Path.Combine(fakeObs, "basic", "scenes", "Dry.json"), collection.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonObject SyntheticCollection() => new()
    {
        ["name"] = "Dry",
        ["sources"] = new JsonArray(
            Source("Secret Scene", "scene", new JsonObject { ["items"] = new JsonArray(new JsonObject { ["source"] = "TokenBrowser" }) }),
            Source("TokenBrowser", "browser_source", new JsonObject { ["url"] = "https://example.invalid/widgets/FAKE0TOKEN0abcdefghijklmnop0123456789" }, new JsonArray(Source("Green Filter", "chroma_key_filter_v2"))),
            Source("Local File", "image_source", new JsonObject { ["file"] = @"C:\Synthetic\secret.png" }),
            Source("Flat Color", "color_source_v3", new JsonObject { ["color"] = 1 }))
    };

    private static JsonObject Source(string name, string kind, JsonObject? settings = null, JsonArray? filters = null)
    {
        var source = new JsonObject { ["name"] = name, ["id"] = kind, ["settings"] = settings ?? [] };
        if (filters is not null)
        {
            source["filters"] = filters;
        }

        return source;
    }

    private static void DeleteFolder(string folder)
    {
        for (var i = 0; i < 10 && Directory.Exists(folder); i++)
        {
            try { Directory.Delete(folder, true); }
            catch { Thread.Sleep(200); }
        }
    }
}
