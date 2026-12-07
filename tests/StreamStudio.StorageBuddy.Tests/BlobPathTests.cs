using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.Tests;

public sealed class BlobPathTests
{
    [Fact]
    public void Combines_and_normalizes_a_folder_path()
    {
        var path = BlobPath.Combine("Videos/Final/", "Opening.mp4");

        Assert.Equal("Videos/Final/Opening.mp4", path);
        Assert.Equal("Videos/Final", BlobPath.Parent(path));
        Assert.Equal("Opening.mp4", BlobPath.Leaf(path));
        Assert.Equal(["Videos", "Videos/Final"], BlobPath.Parents("Videos/Final/"));
    }

    [Fact]
    public void The_root_has_no_prefix()
    {
        Assert.Equal("", BlobPath.NormalizePrefix("/"));
        Assert.Equal("", BlobPath.PrefixOf(""));
        Assert.Equal("A", BlobPath.Combine(null, "A"));
    }

    [Fact]
    public void Preserves_spaces_that_are_part_of_an_existing_blob_path()
    {
        Assert.Equal("  Source files  /Final", BlobPath.NormalizePrefix("/  Source files  /Final/"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".storagebuddy-folder")]
    [InlineData("one/two")]
    [InlineData("one\\two")]
    [InlineData(" name")]
    [InlineData("name ")]
    [InlineData("bad\u0001name")]
    public void Rejects_names_that_would_hide_or_rewrite_folder_boundaries(string name)
    {
        var exception = Assert.Throws<StorageBuddyException>(() => BlobPath.ValidateName(name));

        Assert.Equal(StorageProblem.Invalid, exception.Problem);
    }

    [Fact]
    public void Recognizes_only_the_reserved_folder_marker()
    {
        Assert.True(BlobPath.IsFolderMarker("Projects/Launch/.storagebuddy-folder"));
        Assert.False(BlobPath.IsFolderMarker("Projects/Launch/.storagebuddy-folder.txt"));
    }

    [Fact]
    public void Rejects_remote_paths_with_traversal_or_empty_segments()
    {
        Assert.Throws<StorageBuddyException>(() => BlobPath.NormalizePrefix("a/../b"));
        Assert.Throws<StorageBuddyException>(() => BlobPath.NormalizePrefix("a//b"));
    }
}
