using System.Text.RegularExpressions;

namespace StreamStudio.Core.Tests.Presentation;

/// <summary>
/// Hand-built Razor (RenderTreeBuilder) code isn't type-checked: a plain EventCallback given to a Fluent button's
/// OnClick compiles, then crashes the window as soon as it opens (it did in the Effects window).
/// </summary>
public sealed partial class HandBuiltRazorCallbackTests
{
    [Fact]
    public void HandBuiltOnClickUsesATypedMouseCallback()
    {
        var app = Path.Combine(FindRepoRoot(), "src", "StreamStudio.App");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase) && !f.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase));

        var failures = new List<string>();
        var typed = 0;
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (UntypedOnClick().IsMatch(lines[i])) failures.Add($"{Path.GetRelativePath(app, file)}:{i + 1}");
                if (TypedOnClick().IsMatch(lines[i])) typed++;
            }
        }

        Assert.True(typed > 0, "Expected to find the hand-built buttons in the Effects window and the settings form.");
        Assert.True(failures.Count == 0, "Use EventCallback.Factory.Create<MouseEventArgs>(...) for a hand-built OnClick:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not find StreamStudio.slnx above the test output folder.");
    }

    [GeneratedRegex(@"AddAttribute\([^,]+,\s*""OnClick""\s*,\s*EventCallback\.Factory\.Create\(")]
    private static partial Regex UntypedOnClick();

    [GeneratedRegex(@"AddAttribute\([^,]+,\s*""OnClick""\s*,\s*EventCallback\.Factory\.Create<MouseEventArgs>\(")]
    private static partial Regex TypedOnClick();
}
