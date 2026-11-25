using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.Tests.History;

/// <summary>Every place a change is recorded from has a plain name in the Recent changes list.</summary>
public sealed class HistoryAreasTests
{
    [Fact]
    public void Every_area_has_a_plain_name()
    {
        Assert.True(HistoryAreas.All.Count >= 21);
        foreach (var area in HistoryAreas.All)
        {
            var name = HistoryWords.AreaName(area);
            Assert.False(name == "Other", $"The area \"{area}\" has no name in HistoryWords.AreaName.");
            Assert.False(string.IsNullOrWhiteSpace(name));
        }
    }

    [Fact]
    public void Looks_use_the_apps_own_name_for_them_because_they_are_also_edited_in_the_Studio()
    {
        Assert.Equal(StreamStudio.Core.Presentation.FaceLooks.FaceLookWords.SavedTitle, HistoryWords.AreaName(HistoryAreas.Looks));
    }

    [Fact]
    public void Areas_are_unique()
    {
        Assert.Equal(HistoryAreas.All.Count, HistoryAreas.All.Distinct().Count());
    }

    [Fact]
    public void No_recorder_uses_a_raw_area_string()
    {
        var root = FindRoot();
        var pattern = new System.Text.RegularExpressions.Regex(@"(DelegateEntry|PropertyEntry|GroupEntry|EngineEditEntry|BeginGroup)\(.*""[a-z]+""");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".razor")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            foreach (var line in File.ReadLines(file))
            {
                if (pattern.IsMatch(line)) offenders.Add($"{Path.GetFileName(file)}: {line.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0, "Use HistoryAreas constants: " + string.Join("; ", offenders));
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Can't find the solution folder.");
    }
}
