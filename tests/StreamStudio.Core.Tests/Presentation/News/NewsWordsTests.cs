using System.Reflection;
using System.Text.RegularExpressions;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Presentation.News;
using StreamStudio.Core.Shallot;

namespace StreamStudio.Core.Tests.Presentation.News;

/// <summary>ShallotStudio is called News everywhere she looks, and every line on the page stays plain.</summary>
public sealed partial class NewsWordsTests
{
    private static readonly string[] s_jargon =
    [
        "error", "exception", "http", "oauth", "token", "scope", "401", "null", "json",
    ];

    [Fact]
    public void Every_line_is_plain_words_and_says_News_not_ShallotStudio()
    {
        var lines = AllWords().ToList();

        Assert.True(lines.Count > 15, "Expected the page's lines, the theme names and the News history lines to be checked.");
        Assert.All(lines, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.Equal(line.Trim(), line);
            Assert.All(s_jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("OBS", line, StringComparison.Ordinal);
            Assert.DoesNotContain("Shallot", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("://", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_sidebar_the_page_and_Recent_changes_call_it_News()
    {
        Assert.Equal("News", NewsWords.PageName);
        Assert.Equal(NewsWords.PageName, HistoryWords.AreaName(HistoryAreas.Shallot));
        Assert.Equal("Changed News", HistoryWords.ChangedShallot);
    }

    [Fact]
    public void Every_theme_has_its_own_name_in_the_picker()
    {
        var names = ShallotThemes.All.Select(theme => NewsWords.ThemeName(theme.Id)).ToList();

        Assert.Equal(ShallotThemes.All.Count, names.Distinct().Count());
        Assert.Equal("The Glomerulus", NewsWords.ThemeName(ShallotThemes.Default.Id));
    }

    [Fact]
    public void No_page_shows_the_word_ShallotStudio()
    {
        var root = FindRepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src", "StreamStudio.App", "Components"), "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "StreamStudio.Core", "Presentation"), "*.cs", SearchOption.AllDirectories));

        var shown = new List<string>();
        foreach (var file in files)
        {
            var lines = Comments().Replace(File.ReadAllText(file), string.Empty).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.Contains("ShallotStudio", StringComparison.Ordinal)) continue;
                if (line.StartsWith("@inject", StringComparison.Ordinal) || line.Contains("Logger.", StringComparison.Ordinal)) continue;
                shown.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {line}");
            }
        }

        Assert.True(shown.Count == 0, "Say News on screen, not ShallotStudio:" + Environment.NewLine + string.Join(Environment.NewLine, shown));
    }

    private static IEnumerable<string> AllWords()
    {
        foreach (var field in typeof(NewsWords).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string)) yield return (string)field.GetRawConstantValue()!;
        }

        foreach (var theme in ShallotThemes.All) yield return NewsWords.ThemeName(theme.Id);
        yield return NewsWords.ThemeName("unknown");
        yield return HistoryWords.AreaName(HistoryAreas.Shallot);
        yield return HistoryWords.ChangedShallot;
        yield return HistoryWords.ChangedNewsTheme;
        yield return HistoryWords.ChangedSlogan;
        yield return ShallotBroadcast.NetworkBugName;
        yield return ShallotBroadcast.LowerThirdName;
        yield return ShallotBroadcast.TickerName;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"@\*.*?\*@|<!--.*?-->|/\*.*?\*/|^[ \t]*//[^\n]*", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Comments();
}
