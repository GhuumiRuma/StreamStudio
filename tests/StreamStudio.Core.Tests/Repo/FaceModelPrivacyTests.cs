using System.Text.RegularExpressions;

namespace StreamStudio.Core.Tests.Repo;

/// <summary>
/// The face models run on Microsoft's ONNX Runtime, which writes usage notes about every model it opens to Windows'
/// diagnostics log unless told not to. Telling it has to happen before the first model opens, so models are opened in
/// one place that does it first, and nowhere else.
/// </summary>
public sealed partial class FaceModelPrivacyTests
{
    private static readonly string Makeup = Path.Combine(FindRepoRoot(), "src", "StreamStudio.Engine", "Makeup");

    [Fact]
    public void Models_are_opened_in_one_place_and_the_runtime_is_set_up_in_one_place()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(FindRepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .ToList();

        Assert.Equal(["FaceModels.cs"], sources.Where(s => OpensAModel().IsMatch(s.Text)).Select(s => s.Name));
        Assert.Equal(["OrtPrivacy.cs"], sources.Where(s => TouchesTheRuntime().IsMatch(s.Text)).Select(s => s.Name));
    }

    [Fact]
    public void The_usage_reporting_is_switched_off_before_the_first_model_opens()
    {
        var models = File.ReadAllText(Path.Combine(Makeup, "FaceModels.cs"));
        var switchedOff = models.IndexOf("OrtPrivacy.Apply()", StringComparison.Ordinal);
        var opened = OpensAModel().Match(models).Index;
        Assert.True(switchedOff >= 0 && switchedOff < opened, "FaceModels must call OrtPrivacy.Apply() before it creates a session.");

        var privacy = File.ReadAllText(Path.Combine(Makeup, "OrtPrivacy.cs"));
        Assert.Contains("OrtEnv.Instance().DisableTelemetryEvents()", privacy, StringComparison.Ordinal);
        Assert.Contains("ORT_DISABLE_TELEMETRY", privacy, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException("Could not find StreamStudio.slnx above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"new\s+InferenceSession\s*\(")]
    private static partial Regex OpensAModel();

    [GeneratedRegex(@"\bOrtEnv\b")]
    private static partial Regex TouchesTheRuntime();
}
