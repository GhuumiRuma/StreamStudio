using System.Text;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Storage;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ss-atomic-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Writing_text_replaces_the_file_and_leaves_no_temporary_file()
    {
        var path = Path.Combine(_folder, "a.ini");
        File.WriteAllText(path, "old");

        AtomicFile.WriteText(path, "new", new UTF8Encoding(false), ".streamstudio.tmp");

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public void Writing_text_keeps_the_byte_order_mark_only_when_the_encoding_has_one()
    {
        var plain = Path.Combine(_folder, "plain.ini");
        var marked = Path.Combine(_folder, "marked.ini");

        AtomicFile.WriteText(plain, "x", new UTF8Encoding(false));
        AtomicFile.WriteText(marked, "x", new UTF8Encoding(true));

        Assert.Equal([(byte)'x'], File.ReadAllBytes(plain));
        Assert.Equal([0xEF, 0xBB, 0xBF, (byte)'x'], File.ReadAllBytes(marked));
    }

    [Fact]
    public void Writing_bytes_creates_a_missing_file()
    {
        var path = Path.Combine(_folder, "new.json");

        AtomicFile.WriteBytes(path, [1, 2, 3]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_write_that_fails_keeps_the_old_file_and_cleans_up_after_itself()
    {
        var path = Path.Combine(_folder, "kept.json");
        File.WriteAllText(path, "old");
        using var holding = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.ThrowsAny<Exception>(() => AtomicFile.WriteBytes(path, [9]));

        holding.Dispose();
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_durable_write_keeps_the_old_copy_as_the_backup()
    {
        var path = Path.Combine(_folder, "studio.json");
        var backup = path + ".bak";

        AtomicFile.WriteDurably(path, [1], backup);
        Assert.False(File.Exists(backup));

        AtomicFile.WriteDurably(path, [2], backup);

        Assert.Equal([2], File.ReadAllBytes(path));
        Assert.Equal([1], File.ReadAllBytes(backup));
        Assert.False(File.Exists(path + AtomicFile.TemporarySuffix));
    }

    [Fact]
    public void A_durable_write_without_a_backup_just_replaces()
    {
        var path = Path.Combine(_folder, "secrets.bin");

        AtomicFile.WriteDurably(path, [1]);
        AtomicFile.WriteDurably(path, [2]);

        Assert.Equal([2], File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public void Clearing_away_a_file_never_throws()
    {
        var file = Path.Combine(_folder, "gone.bin");
        var locked = Path.Combine(_folder, "locked.bin");
        File.WriteAllText(file, "x");
        File.WriteAllText(locked, "x");

        AtomicFile.TryDelete(null);
        AtomicFile.TryDelete(Path.Combine(_folder, "never-was.bin"));
        AtomicFile.TryDelete(Path.Combine(_folder, "no-such-folder", "never-was.bin"));
        AtomicFile.TryDelete(file);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AtomicFile.TryDelete(locked);
        }

        Assert.False(File.Exists(file));
        Assert.True(File.Exists(locked));
    }
}
