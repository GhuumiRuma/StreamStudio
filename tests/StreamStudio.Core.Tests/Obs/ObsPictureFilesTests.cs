using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsPictureFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-obs-pictures-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void CopiesOnceAndKeepsWorkingAfterTheOriginalIsDeleted()
    {
        var media = Directory.CreateDirectory(Path.Combine(_root, "media")).FullName;
        var pictures = Path.Combine(_root, "obs-pictures");
        var original = Path.Combine(media, "abc123.png");
        File.WriteAllBytes(original, [1, 2, 3, 4]);

        var copy = ObsPictureFiles.CopyForObs(original, pictures);
        var again = ObsPictureFiles.CopyForObs(original, pictures);
        File.Delete(original);

        Assert.Equal(copy, again);
        Assert.Equal(Path.Combine(pictures, "abc123.png"), copy);
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(copy));
    }

    [Fact]
    public void MissingPictureGivesAPlainMessage()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ObsPictureFiles.CopyForObs(Path.Combine(_root, "gone.png"), Path.Combine(_root, "out")));

        Assert.Contains("isn't in your media", ex.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
