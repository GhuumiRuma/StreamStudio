using System.Text.RegularExpressions;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Presentation.Engine;

public sealed partial class BuiltInObsWordingGuardTests
{
    private static readonly string[] OwnObsOnlyFiles =
    [
        @"StreamStudio.App\Components\Pages\ObsSetup.razor",
        @"StreamStudio.App\Components\Studio\ObsBackgroundCard.razor",
        @"StreamStudio.App\Components\Studio\TwitchFixCard.razor",
        @"StreamStudio.App\Components\Obs\",
        @"StreamStudio.Core\Presentation\Obs\ObsPagePresenter.cs",
        @"StreamStudio.Core\Presentation\Obs\TwitchFixWords.cs",
    ];

    private static readonly string[] ModeGatedOrImportFiles =
    [
        @"StreamStudio.App\Components\GoLive\DestinationHelp.razor",
        @"StreamStudio.App\Components\Layout\NavMenu.razor",
        @"StreamStudio.App\Components\Pages\About.razor",
        @"StreamStudio.App\Components\Pages\BringOver.razor",
        @"StreamStudio.App\Components\Pages\EngineSetup.razor",
        @"StreamStudio.App\Components\Pages\GoLive.razor",
        @"StreamStudio.App\Components\Pages\SettingsPage.razor",
        @"StreamStudio.App\Components\Pages\Welcome.razor",
        @"StreamStudio.App\Components\Pages\Shortcuts.razor",
        @"StreamStudio.App\Components\Pages\Stickers.razor",

        @"StreamStudio.App\Components\Pages\StudioPage.razor",
        @"StreamStudio.App\Components\Studio\AddSourceDialog.razor",
        @"StreamStudio.App\Components\Studio\AudioMixer.razor",
        @"StreamStudio.App\Components\Studio\DeviceSelect.razor",
        @"StreamStudio.App\Components\Shared\CloseChoiceHost.razor",
        @"StreamStudio.App\Components\Studio\LivePicture.razor",
        @"StreamStudio.App\Components\Studio\LivePictureImage.razor",
        @"StreamStudio.App\Components\Studio\ObsStatusBanner.razor",
        @"StreamStudio.App\Components\Studio\QualityPanel.razor",
        @"StreamStudio.App\Components\Studio\SourceSettingsDialog.razor",
        @"StreamStudio.App\Components\Studio\WhatsNewNotice.razor",
        @"StreamStudio.App\Components\Widgets\OverlayHint.razor",
        @"StreamStudio.Core\Presentation\Engine\VideoEnginePresenter.cs",
        @"StreamStudio.Core\Presentation\GoLive\GoLivePresenter.cs",
        @"StreamStudio.Core\Presentation\GoLive\GoLiveWords.cs",
        @"StreamStudio.Core\Presentation\Settings\DiagnosticsBuilder.cs",
        @"StreamStudio.Core\Presentation\Settings\SettingsPageWords.cs",
        @"StreamStudio.Core\Presentation\Shortcuts\ShortcutsPresenter.cs",
        @"StreamStudio.Core\Presentation\Studio\AddSourceWords.cs",
        @"StreamStudio.Core\Presentation\Studio\SourceSettingsWords.cs",
        @"StreamStudio.Core\Presentation\Studio\StudioPresenter.cs",
    ];

    private static readonly string[] AllowedVisiblePhrases =
    [
        "Bring my changes over from OBS",
        "Copy from OBS",
        "Copy my scenes from OBS",
        "Copy my scenes from OBS / Streamlabs",
        "My own OBS (advanced)",
        "OBS Studio is open", // running-app warning names the app holding devices/encoder
        "Streamlabs is open", // running-app warning names the app holding devices/encoder
        "Copy from Streamlabs",
        "Copy my scenes from Streamlabs",
    ];

    [Fact]
    public void BuiltInVisibleTextDoesNotSayObsExceptAllowedImportAndAppNames()
    {
        var root = FindRepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "StreamStudio.Core", "Presentation"), "*.cs", SearchOption.AllDirectories))
            .Where(path => path.Contains(Path.Combine("StreamStudio.App", "Components"), StringComparison.Ordinal)
                || path.Contains(Path.Combine("StreamStudio.Core", "Presentation"), StringComparison.Ordinal));

        var failures = new List<string>();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(Path.Combine(root, "src"), file);
            var text = StripComments(File.ReadAllText(file));
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.Contains("OBS", StringComparison.Ordinal)) continue;
                if (!LooksUserVisible(line)) continue;
                if (AllowedByRule(relative, line)) continue;
                failures.Add($"{relative}:{i + 1}: {line}");
            }
        }

        Assert.True(failures.Count == 0,
            "Built-in-mode UI text must not say OBS except the reviewed import/settings/running-app phrases. "
            + "Use StudioUi.Say/EngineWording for shared text, or gate own-OBS-only text. Unexpected lines:" + Environment.NewLine
            + string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void WordingHelperRemovesObsFromSharedBuiltInMessages()
    {
        var sharedMessages = new[]
        {
            "OBS isn't connected, so nothing can be added right now.",
            "Asking OBS what it can add…",
            "Couldn't get the list from OBS.",
            "This is the video OBS sends to Stream Studio, and Stream Studio sends to each platform.",
            "Stream Studio sends Twitch your OBS stream unchanged.",
            "Test messages appear only in the in-app preview, not in OBS.",
            "OBS doesn't know how big it is yet.",
        };

        foreach (var message in sharedMessages)
        {
            Assert.DoesNotContain("OBS", EngineWording.ForEngine(message), StringComparison.Ordinal);
        }
    }

    private static bool AllowedByRule(string relative, string line)
    {
        if (OwnObsOnlyFiles.Any(prefix => relative.StartsWith(prefix, StringComparison.Ordinal))) return true;
        if (ModeGatedOrImportFiles.Any(path => relative.Equals(path, StringComparison.Ordinal))) return true;
        if (line.Contains("STREAMSTUDIO_", StringComparison.Ordinal)) return true;
        if (line.Contains("StudioUi.Say(", StringComparison.Ordinal) || line.Contains("EngineWording.ForEngine", StringComparison.Ordinal)) return true;
        if (line.Contains("BuiltIn ? null : \"OBS \"", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Pages\About.razor", StringComparison.Ordinal) && (line.Contains("!BuiltIn", StringComparison.Ordinal) || line.Contains("BuiltIn ?", StringComparison.Ordinal))) return true;
        if (relative.EndsWith(@"Shared\VideoEngineChoice.razor", StringComparison.Ordinal) && line.Contains("ShowOwnObsDetails", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Core\Presentation\Engine\VideoEnginePresenter.cs", StringComparison.Ordinal) && line.Contains("OwnObs", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Core\Presentation\Engine\VideoEnginePresenter.cs", StringComparison.Ordinal) && line.Contains("SetupIntro", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Core\Presentation\Chat\ChatOnStreamPresenter.cs", StringComparison.Ordinal) && line.Contains("OwnObs", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Core\Presentation\FaceLooks\FaceLookWords.cs", StringComparison.Ordinal) && line.Contains("your own OBS", StringComparison.Ordinal)) return true; // shown only when the person isn't on the built-in engine
        if (relative.EndsWith(@"Core\Presentation\Studio\StudioPresenter.cs", StringComparison.Ordinal)) return true;
        if (relative.EndsWith(@"Core\Presentation\GoLive\GoLivePresenter.cs", StringComparison.Ordinal)) return true;
        return AllowedVisiblePhrases.Any(phrase => line.Contains(phrase, StringComparison.Ordinal));
    }

    private static bool LooksUserVisible(string line)
    {
        if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("///", StringComparison.Ordinal) || line.StartsWith("@*", StringComparison.Ordinal)) return false;
        if (!line.Contains('"') && !line.Contains('>')) return false;
        if (line.Contains("Logger.", StringComparison.Ordinal)) return false;
        return true;
    }

    private static string StripComments(string text)
    {
        text = RazorComment().Replace(text, string.Empty);
        text = BlockComment().Replace(text, string.Empty);
        return text;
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

    [GeneratedRegex("@\\*.*?\\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex("/\\*.*?\\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();
}
