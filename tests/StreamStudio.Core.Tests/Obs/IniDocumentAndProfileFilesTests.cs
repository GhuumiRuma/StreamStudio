using System.Text;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class IniDocumentAndProfileFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "StreamStudioCoreTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void IniDocumentKeepsCommentsOrderLineEndingsAndBomWhileEditing()
    {
        var text = "\uFEFF; top\r\n[General]\r\nName=Old\r\n# note\r\n\r\n[Auth]\r\nType=Twitch\r\n";
        var ini = IniDocument.Parse(text);
        Assert.True(ini.HasBom);
        Assert.Equal("\r\n", ini.NewLine);
        Assert.Equal("Old", ini.Get("General", "Name"));

        ini.Set("General", "Name", "New");
        ini.Set("General", "Added", "1");
        ini.Remove("Auth", "Type");
        var roundTrip = ini.ToText();

        Assert.Contains("; top\r\n[General]\r\nName=New\r\n# note\r\nAdded=1\r\n", roundTrip, StringComparison.Ordinal);
        Assert.Contains("[Auth]\r\n", roundTrip, StringComparison.Ordinal);
        Assert.DoesNotContain("Type=Twitch", roundTrip, StringComparison.Ordinal);
    }

    [Fact]
    public void FindsActiveProfileFromUserIniBeforeGlobalIniAndRemovesOnlyTwitchTokens()
    {
        var userProfile = CreateProfile("UserProfile", "User name");
        CreateProfile("GlobalProfile", "Global name");
        File.WriteAllText(Path.Combine(_root, "global.ini"), "[Basic]\nProfileDir=GlobalProfile\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(_root, "user.ini"), "[Basic]\nProfileDir=UserProfile\n", Encoding.UTF8);
        var basicPath = Path.Combine(userProfile, ObsProfileFiles.BasicIniName);
        File.WriteAllText(basicPath, "[General]\nName=User name\n[Auth]\nType=Twitch\nOther=keep\n[Twitch]\nName=keep\nRefreshToken=remove\nToken=remove\nExpireTime=remove\nScopeVer=remove\n", Encoding.UTF8);

        var active = Assert.IsType<ObsProfileLocation>(ObsProfileFiles.FindActive(_root));
        Assert.Equal("User name", active.Name);
        var basic = IniDocument.Load(basicPath);
        Assert.True(ObsProfileFiles.HasTwitchSignIn(basic));
        var changes = ObsProfileFiles.RemoveTwitchSignIn(basic);
        basic.Save(basicPath);
        var saved = IniDocument.Load(basicPath);

        Assert.Equal(5, changes.Count);
        Assert.Null(saved.Get("Auth", "Type"));
        Assert.Equal("keep", saved.Get("Auth", "Other"));
        Assert.Equal("keep", saved.Get("Twitch", "Name"));
        Assert.Null(saved.Get("Twitch", "RefreshToken"));
    }

    [Fact]
    public void BackupCopiesProfileWithReadme()
    {
        var profileFolder = CreateProfile("Profile", "Camera profile");
        var profile = new ObsProfileLocation(_root, profileFolder, "Camera profile");
        var backup = ObsProfileFiles.Backup(profile, Path.Combine(_root, "backups"), "test", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        Assert.True(File.Exists(Path.Combine(backup, "README.txt")));
        Assert.True(File.Exists(Path.Combine(backup, "Profile", ObsProfileFiles.BasicIniName)));
    }

    private string CreateProfile(string dir, string name)
    {
        var folder = Path.Combine(_root, "basic", "profiles", dir);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ObsProfileFiles.BasicIniName), $"[General]\nName={name}\n", Encoding.UTF8);
        return folder;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
