using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Storage;

public sealed class EmoteExporterTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-emotes-" + Guid.NewGuid().ToString("N"));

    private EmoteExporter Exporter() => new(_root, NullLogger<EmoteExporter>.Instance);

    private static Dictionary<int, byte[]> FullSet() => EmoteRules.Sizes.ToDictionary(s => s, _ => Png);

    [Fact]
    public void Saves_one_png_per_twitch_size()
    {
        var result = Exporter().Save("Happy Dance!", FullSet());

        Assert.True(result.Success);
        Assert.Equal(["HappyDance-28.png", "HappyDance-56.png", "HappyDance-112.png"], result.Files.Select(Path.GetFileName));
        Assert.All(result.Files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void Saves_animated_emotes_as_gifs()
    {
        byte[] gif = [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0];
        var set = EmoteRules.Sizes.ToDictionary(s => s, _ => gif);

        var result = Exporter().Save("spin", set, animated: true);

        Assert.True(result.Success);
        Assert.All(result.Files, f => Assert.EndsWith(".gif", f));
        Assert.False(Exporter().Save("spin", FullSet(), animated: true).Success);
    }

    [Fact]
    public void Never_overwrites_an_earlier_set()
    {
        var first = Exporter().Save("wave", FullSet());
        var second = Exporter().Save("wave", FullSet());

        Assert.NotEqual(first.Folder, second.Folder);
    }

    [Fact]
    public void Rejects_a_missing_size_and_non_png_data()
    {
        var missing = FullSet();
        missing.Remove(56);
        var notPng = FullSet();
        notPng[28] = [1, 2, 3, 4, 5, 6, 7, 8, 9];

        Assert.False(Exporter().Save("a", missing).Success);
        Assert.False(Exporter().Save("a", notPng).Success);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void Rejects_files_over_the_twitch_limit()
    {
        var big = FullSet();
        big[112] = [.. Png, .. new byte[EmoteRules.MaxBytes]];

        Assert.False(Exporter().Save("big", big).Success);
    }

    [Theory]
    [InlineData("../..\\evil", "evil")]
    [InlineData("  ", "emote")]
    [InlineData(null, "emote")]
    public void Names_are_safe_for_the_file_system(string? input, string expected) =>
        Assert.Equal(expected, EmoteRules.SafeName(input));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
