using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Storage;

public sealed class PathGuardTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ss-guard", "tools");

    [Theory]
    [InlineData("a.exe", true)]
    [InlineData(@"sub\deep\a.exe", true)]
    [InlineData(@"..\other\a.exe", false)]
    [InlineData(@"sub\..\..\a.exe", false)]
    [InlineData(@"..\tools2\a.exe", false)]
    [InlineData("", false)]
    public void A_path_counts_only_when_it_is_inside_the_folder(string relative, bool expected) =>
        Assert.Equal(expected, PathGuard.IsUnder(relative.Length == 0 ? "" : Path.Combine(Root, relative), Root));

    [Fact]
    public void The_folder_itself_is_not_inside_itself()
    {
        Assert.False(PathGuard.IsUnder(Root, Root));
    }

    [Fact]
    public void Letter_case_and_a_trailing_slash_make_no_difference()
    {
        Assert.True(PathGuard.IsUnder(Path.Combine(Root.ToUpperInvariant(), "a.exe"), Root + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Nothing_is_inside_an_empty_or_unusable_folder()
    {
        Assert.False(PathGuard.IsUnder(Path.Combine(Root, "a.exe"), null));
        Assert.False(PathGuard.IsUnder(Path.Combine(Root, "a.exe"), " "));
        Assert.False(PathGuard.IsUnder(null, Root));
        Assert.False(PathGuard.IsUnder("a\0b", Root));
    }
}
