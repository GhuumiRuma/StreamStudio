using System.Text;
using System.Text.RegularExpressions;

namespace StreamStudio.Core.Tests.Repo;

/// <summary>
/// Browsers drop invalid CSS without any error. One unclosed <c>var(</c> swallows every rule after it, and in the
/// scoped-CSS bundle that includes every later component's styles. These checks catch that kind of typo in the build.
/// </summary>
public sealed class StylesheetSyntaxTests
{
    public static TheoryData<string> Stylesheets()
    {
        var src = Path.Combine(FindDesktopRoot(), "src");
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.css", SearchOption.AllDirectories)
                     .Where(f => !IsBuildOutput(f))
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            data.Add(Path.GetRelativePath(src, file));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Stylesheets))]
    public void StylesheetIsWellFormed(string relativePath)
    {
        var css = File.ReadAllText(Path.Combine(FindDesktopRoot(), "src", relativePath));
        var problems = StylesheetChecker.Check(css);
        Assert.True(problems.Count == 0, $"{relativePath}: {string.Join("; ", problems)}");
    }

    [Theory]
    [InlineData(".a { gap: var(--app-gap; }\n.b { color: red; }", "line 1")]
    [InlineData(".a { color: red; \n.b { color: blue; }", "never closed")]
    [InlineData(".a { color: red; } }", "no matching")]
    [InlineData(".x :global(.y) { color: red; }", ":global(")]
    public void CheckerReportsBrokenStylesheets(string css, string expected)
    {
        var problems = StylesheetChecker.Check(css);
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".a { background: url(\"x(1).png\"); content: \")\"; }")]
    [InlineData("/* ( { [ */ .a ::deep .b { width: calc(100% - var(--w, 10px)); }")]
    [InlineData("@media (max-width: 900px) { .a { grid-template-columns: repeat(2, minmax(0, 1fr)); } }")]
    public void CheckerAcceptsValidStylesheets(string css)
    {
        Assert.Empty(StylesheetChecker.Check(css));
    }

    private static bool IsBuildOutput(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => p is "bin" or "obj" or "node_modules");
    }

    private static string FindDesktopRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
            if (File.Exists(Path.Combine(dir.FullName, "desktop", "StreamStudio.slnx"))) return Path.Combine(dir.FullName, "desktop");
        }

        throw new InvalidOperationException("Couldn't find desktop/StreamStudio.slnx above " + AppContext.BaseDirectory);
    }
}

internal static class StylesheetChecker
{
    public static List<string> Check(string css)
    {
        var problems = new List<string>();
        var text = BlankCommentsAndStrings(css);
        var open = new Stack<(char Bracket, int Line)>();
        var line = 1;
        foreach (var ch in text)
        {
            if (ch == '\n') { line++; continue; }
            if (ch is '(' or '{' or '[') { open.Push((ch, line)); continue; }
            if (ch is not (')' or '}' or ']')) continue;

            var expected = ch switch { ')' => '(', '}' => '{', _ => '[' };
            if (open.Count == 0)
            {
                problems.Add($"line {line}: '{ch}' has no matching '{expected}'");
                return problems;
            }

            var top = open.Pop();
            if (top.Bracket != expected)
            {
                problems.Add($"line {top.Line}: '{top.Bracket}' is closed by '{ch}' on line {line}");
                return problems;
            }
        }

        foreach (var (bracket, at) in open.Reverse()) problems.Add($"line {at}: '{bracket}' is never closed");

        foreach (Match m in Regex.Matches(text, @":global\s*\("))
        {
            problems.Add($"line {LineOf(text, m.Index)}: ':global(' isn't supported by Blazor scoped CSS; use '::deep' or a plain ancestor selector");
        }

        return problems;
    }

    private static string BlankCommentsAndStrings(string css)
    {
        var sb = new StringBuilder(css.Length);
        for (var i = 0; i < css.Length; i++)
        {
            if (css[i] == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                var end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? css.Length : end + 2;
                for (; i < end; i++) sb.Append(css[i] == '\n' ? '\n' : ' ');
                i--;
                continue;
            }

            if (css[i] is '"' or '\'')
            {
                var quote = css[i];
                sb.Append(' ');
                for (i++; i < css.Length && css[i] != quote && css[i] != '\n'; i++)
                {
                    if (css[i] == '\\' && i + 1 < css.Length) { sb.Append(' '); i++; }
                    sb.Append(' ');
                }

                if (i < css.Length) sb.Append(css[i] == '\n' ? '\n' : ' ');
                continue;
            }

            sb.Append(css[i]);
        }

        return sb.ToString();
    }

    private static int LineOf(string text, int index) => 1 + text.AsSpan(0, index).Count('\n');
}
