using System.Security.Cryptography;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// The rules for the files My recordings keeps: what counts as an id and a format, where a sound may be, and how a
/// failure is described without saying what it was about.
/// </summary>
public sealed class RecordingFilesTests : IDisposable
{
    private const string Id = "0123456789abcdef0123456789abcdef";
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ss-recording-files-" + Guid.NewGuid().ToString("N"));

    public RecordingFilesTests() => Directory.CreateDirectory(_folder);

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
    public void New_ids_are_valid_and_never_repeat()
    {
        var ids = Enumerable.Range(0, 200).Select(_ => RecordingFiles.NewId()).ToArray();

        Assert.All(ids, id => Assert.True(RecordingFiles.IsValidId(id), id));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(Id, true)]
    [InlineData("ffffffffffffffffffffffffffffffff", true)]
    [InlineData("00000000000000000000000000000000", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    [InlineData("g123456789abcdef0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcdef.wav", false)]
    [InlineData("..", false)]
    [InlineData(@"..\..\outside", false)]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef", false)]
    public void An_id_is_exactly_32_lowercase_letters_and_digits(string? id, bool valid) =>
        Assert.Equal(valid, RecordingFiles.IsValidId(id));

    [Fact]
    public void An_id_with_anything_odd_in_it_is_not_an_id()
    {
        foreach (var odd in new[] { "\n", "\r\n", "\0", " ", "\t", "\u200b", "\u0663", "\uff41" })
        {
            Assert.False(RecordingFiles.IsValidId(Id + odd), odd);
            Assert.False(RecordingFiles.IsValidId(Id[..31] + odd), odd);
            Assert.False(RecordingFiles.IsValidId(odd + Id[1..]), odd);
        }
    }

    [Theory]
    [InlineData(null, "wav")]
    [InlineData("", "wav")]
    [InlineData("   ", "wav")]
    [InlineData("wav", "wav")]
    [InlineData(" WAV ", "wav")]
    [InlineData("Mp3", "mp3")]
    [InlineData("ogg", "ogg")]
    [InlineData("exe", null)]
    [InlineData("flac", null)]
    [InlineData("../x", null)]
    [InlineData("wav.exe", null)]
    [InlineData(".wav", null)]
    public void A_format_is_one_of_the_three_Stream_Studio_keeps(string? format, string? expected) =>
        Assert.Equal(expected, RecordingFiles.NormalizeFormat(format));

    [Theory]
    [InlineData("wav", true)]
    [InlineData("mp3", true)]
    [InlineData("ogg", true)]
    [InlineData("WAV", false)]
    [InlineData(" wav", false)]
    [InlineData("exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_exact_lowercase_formats_are_known(string? format, bool known) =>
        Assert.Equal(known, RecordingFiles.IsKnownFormat(format));

    [Fact]
    public void A_kept_sound_is_called_its_id_and_format_and_is_inside_the_folder()
    {
        var folder = Path.GetFullPath(_folder);

        Assert.Equal(Path.Combine(folder, Id + ".wav"), RecordingFiles.MasterPath(_folder, Id, "wav"));
        Assert.Equal(Path.Combine(folder, Id + ".mp3"), RecordingFiles.MasterPath(_folder + Path.DirectorySeparatorChar, Id, "mp3"));
        Assert.Equal(Path.Combine(folder, Id + ".ogg"), RecordingFiles.MasterPath(_folder, Id, "ogg"));
        Assert.Equal(Path.Combine(folder, Id + ".tmp"), RecordingFiles.TempPath(_folder, Id));
    }

    [Fact]
    public void Nothing_that_is_not_an_id_and_a_known_format_gets_a_path()
    {
        var hostileIds = new[]
        {
            null,
            "",
            "..",
            @"..\outside",
            "../outside",
            Path.Combine(_folder, "outside"),
            Id.ToUpperInvariant(),
            Id + "\n",
            Id + @"\..\" + Id,
            Id[..31],
            Id + "0",
        };
        foreach (var hostile in hostileIds)
        {
            Assert.Null(RecordingFiles.MasterPath(_folder, hostile, "wav"));
            Assert.Null(RecordingFiles.TempPath(_folder, hostile));
        }

        foreach (var format in new[] { null, "", "exe", "WAV", "wav ", @"wav\..\..\x", "../x", "wav:stream" })
        {
            Assert.Null(RecordingFiles.MasterPath(_folder, Id, format));
        }
    }

    [Fact]
    public void A_fingerprint_is_64_lowercase_hex_digits()
    {
        var good = new string('a', 64);

        Assert.True(RecordingFiles.IsValidHash(good));
        Assert.True(RecordingFiles.IsValidHash(Convert.ToHexStringLower(SHA256.HashData(new byte[] { 1, 2, 3 }))));
        Assert.False(RecordingFiles.IsValidHash(null));
        Assert.False(RecordingFiles.IsValidHash(""));
        Assert.False(RecordingFiles.IsValidHash(good[..63]));
        Assert.False(RecordingFiles.IsValidHash(good + "a"));
        Assert.False(RecordingFiles.IsValidHash(new string('A', 64)));
        Assert.False(RecordingFiles.IsValidHash(new string('g', 64)));
        Assert.False(RecordingFiles.IsValidHash(good[..63] + "\n"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, 0)]
    [InlineData(500, 500)]
    [InlineData(86_400_000, 86_400_000)]
    [InlineData(-1, null)]
    [InlineData(86_400_001, null)]
    [InlineData(int.MaxValue, null)]
    [InlineData(int.MinValue, null)]
    public void A_length_that_cannot_be_right_is_forgotten(int? given, int? expected) =>
        Assert.Equal(expected, RecordingFiles.SaneDuration(given));

    [Fact]
    public void A_full_drive_is_told_apart_from_other_trouble()
    {
        Assert.True(RecordingFiles.IsDiskFull(new IOException("x", DiskFull)));
        Assert.True(RecordingFiles.IsDiskFull(new IOException("x", HandleDiskFull)));
        Assert.Equal(RecordingProblem.DiskFull, RecordingFiles.ProblemFor(new IOException("x", DiskFull)));
        Assert.Equal(RecordingProblem.DiskFull, RecordingFiles.ProblemFor(new IOException("x", HandleDiskFull)));

        var others = new Exception[]
        {
            new IOException("x"),
            new FileNotFoundException("x"),
            new UnauthorizedAccessException("x"),
            new InvalidOperationException("x") { HResult = DiskFull },
            new UnauthorizedAccessException("x") { HResult = DiskFull },
        };
        foreach (var other in others)
        {
            Assert.False(RecordingFiles.IsDiskFull(other), other.GetType().Name);
            Assert.Equal(RecordingProblem.CouldNotAccess, RecordingFiles.ProblemFor(other));
        }
    }

    [Fact]
    public void A_failure_is_described_by_its_kind_and_never_by_what_it_was_about()
    {
        var full = new IOException(@"C:\Users\her\Boss pull secret.wav", DiskFull);
        var denied = RecordingFiles.Describe(new UnauthorizedAccessException(@"Access to the path 'C:\secret' is denied."));

        Assert.Equal("IOException 0x80070070", RecordingFiles.Describe(full));
        Assert.StartsWith("UnauthorizedAccessException 0x", denied, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", denied, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_that_is_there_is_measured_and_one_that_is_not_is_not()
    {
        var file = Path.Combine(_folder, "a.wav");
        File.WriteAllBytes(file, new byte[1234]);

        Assert.True(RecordingFiles.TryStat(file, out var bytes));
        Assert.Equal(1234, bytes);
        Assert.False(RecordingFiles.TryStat(Path.Combine(_folder, "missing.wav"), out var none));
        Assert.Equal(0, none);
        Assert.False(RecordingFiles.TryStat(_folder, out _));
    }

    [Fact]
    public void A_link_is_not_trusted_as_a_sound()
    {
        var real = Path.Combine(_folder, "real.wav");
        var link = Path.Combine(_folder, "link.wav");
        File.WriteAllBytes(real, new byte[100]);
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This PC doesn't let tests make links.");
        }

        Assert.False(RecordingFiles.TryStat(link, out _));
        Assert.True(RecordingFiles.TryStat(real, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(81_920)]
    [InlineData(300_001)]
    public void A_copy_is_exact_and_its_fingerprint_is_right(int length)
    {
        var data = new byte[length];
        new Random(7).NextBytes(data);
        var destination = Path.Combine(_folder, "copy.bin");

        var (hash, bytes) = RecordingFiles.CopyAndHash(new MemoryStream(data), destination);

        Assert.Equal(length, bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), hash);
        Assert.True(RecordingFiles.IsValidHash(hash));
        Assert.Equal(data, File.ReadAllBytes(destination));
        Assert.Equal(hash, RecordingFiles.HashOf(destination));
    }

    [Fact]
    public void A_copy_never_overwrites_a_file_that_is_already_there()
    {
        var destination = Path.Combine(_folder, "taken.bin");
        File.WriteAllText(destination, "mine");

        Assert.ThrowsAny<IOException>(() => RecordingFiles.CopyAndHash(new MemoryStream(new byte[] { 1, 2, 3 }), destination));

        Assert.Equal("mine", File.ReadAllText(destination));
    }

    [Fact]
    public void Clearing_away_a_file_never_throws()
    {
        var file = Path.Combine(_folder, "gone.bin");
        var locked = Path.Combine(_folder, "locked.bin");
        File.WriteAllText(file, "x");
        File.WriteAllText(locked, "x");

        RecordingFiles.TryDelete(null);
        RecordingFiles.TryDelete(Path.Combine(_folder, "never-was.bin"));
        RecordingFiles.TryDelete(Path.Combine(_folder, "no-such-folder", "never-was.bin"));
        RecordingFiles.TryDelete(file);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            RecordingFiles.TryDelete(locked);
        }

        Assert.False(File.Exists(file));
        Assert.True(File.Exists(locked));
    }
}
