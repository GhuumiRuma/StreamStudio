using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class SafeFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ss-safefile-" + Guid.NewGuid().ToString("N"));

    public SafeFileTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Clearing_away_a_file_never_throws()
    {
        var file = Path.Combine(_folder, "gone.bin");
        var locked = Path.Combine(_folder, "locked.bin");
        File.WriteAllText(file, "x");
        File.WriteAllText(locked, "x");

        SafeFile.TryDelete(null);
        SafeFile.TryDelete(Path.Combine(_folder, "never-was.bin"));
        SafeFile.TryDelete(Path.Combine(_folder, "no-such-folder", "never-was.bin"));
        SafeFile.TryDelete(file);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SafeFile.TryDelete(locked);
        }

        Assert.False(File.Exists(file));
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void A_file_in_use_stays_and_says_why()
    {
        var locked = Path.Combine(_folder, "locked.bin");
        File.WriteAllText(locked, "x");

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(SafeFile.TryDelete(locked, out var problem));
            Assert.IsAssignableFrom<IOException>(problem);
        }

        Assert.True(SafeFile.TryDelete(locked, out var none));
        Assert.Null(none);
    }

    [Fact]
    public void A_folder_with_something_in_it_goes_only_with_everything_in_it()
    {
        var folder = Path.Combine(_folder, "full");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "inside.txt"), "x");

        Assert.False(SafeFile.TryDeleteFolder(folder, recursive: false, out var problem));
        Assert.IsAssignableFrom<IOException>(problem);
        Assert.True(SafeFile.TryDeleteFolder(folder, recursive: true));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Only_a_caller_that_asks_has_every_other_failure_left_behind()
    {
        Assert.Throws<ArgumentException>(() => SafeFile.TryDeleteFolder(string.Empty, recursive: true));
        Assert.False(SafeFile.TryDeleteFolder(string.Empty, recursive: true, anyProblem: true));
    }
}