using System.Text.RegularExpressions;

namespace StreamStudio.Core.Tests.Presentation;

/// <summary>
/// A component's copy of its model's state must be taken while it draws. ShouldRender and OnParametersSet are skipped
/// when a render is already queued, so a copy taken there can be stale (the Add a source window stayed on its choices).
/// </summary>
public sealed partial class RazorSnapshotGuardTests
{
    [GeneratedRegex(@"(ShouldRender|OnParametersSet(Async)?)\s*\(\)[^{]*\{(?<body>(?:[^{}]|\{[^{}]*\})*)\}", RegexOptions.Singleline)]
    private static partial Regex Hooks();

    [GeneratedRegex(@"\b_snapshot\s*=")]
    private static partial Regex SnapshotAssignment();

    [Fact]
    public void Components_take_their_state_copy_in_the_markup_not_in_ShouldRender_or_OnParametersSet()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "StreamStudio.App"), "*.razor", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match hook in Hooks().Matches(text))
            {
                if (SnapshotAssignment().IsMatch(hook.Groups["body"].Value))
                {
                    offenders.Add(Path.GetRelativePath(root, file));
                }
            }
        }

        Assert.Empty(offenders);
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
}
