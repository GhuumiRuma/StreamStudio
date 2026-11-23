using System.Text;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>A look in a file, to share with a friend or to open in ReelForge.</summary>
public sealed class FaceLookFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-face-files-" + Guid.NewGuid().ToString("N"));

    public FaceLookFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void A_look_written_to_a_file_reads_back_the_same()
    {
        var path = Path.Combine(_root, "Glam.json");
        var look = FaceLookPresets.Create("Glam")!;
        look.Who = FaceLookWho.Main;
        look.Intensity = 0.7;

        FaceLookFiles.Write(path, look);

        Assert.True(FaceLookFiles.TryRead(path, out var read, out var problem));
        Assert.Equal(string.Empty, problem);
        Assert.Equal("Glam", read.Name);
        Assert.True(read.SameSettingsAs(look));
        Assert.Equal((byte)'{', File.ReadAllBytes(path)[0]);
    }

    [Fact]
    public void A_file_saved_with_a_byte_order_mark_still_opens()
    {
        var path = Path.Combine(_root, "bom.json");
        File.WriteAllText(path, FaceLookPresets.Create("Studio")!.ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.True(FaceLookFiles.TryRead(path, out var read, out _));
        Assert.Equal("Studio", read.Name);
    }

    [Fact]
    public void A_look_with_no_name_takes_the_name_of_its_file()
    {
        var path = Path.Combine(_root, "Studio night.json");
        var nameless = FaceLookPresets.Create("Studio")!;
        nameless.Name = "";
        File.WriteAllText(path, nameless.ToJson());

        Assert.True(FaceLookFiles.TryRead(path, out var read, out _));
        Assert.Equal("Studio night", read.Name);
    }

    [Fact]
    public void A_look_with_no_name_is_written_under_the_name_of_its_file()
    {
        var path = Path.Combine(_root, "Date night.json");
        var nameless = FaceLookPresets.Create("Studio")!;
        nameless.Name = "";

        FaceLookFiles.Write(path, nameless);

        Assert.Equal(string.Empty, nameless.Name);
        Assert.Contains("\"name\": \"Date night\"", File.ReadAllText(path));
    }

    [Fact]
    public void A_look_file_just_under_the_limit_still_opens()
    {
        var path = Path.Combine(_root, "roomy.json");
        File.WriteAllText(path, """{"kind":"face-look","name":"Roomy"}""" + new string(' ', 60 * 1024));

        Assert.True(FaceLookFiles.TryRead(path, out var read, out _));
        Assert.Equal("Roomy", read.Name);
    }

    [Fact]
    public void Files_that_cannot_be_opened_say_why_in_plain_words()
    {
        var notJson = Path.Combine(_root, "notes.json");
        File.WriteAllText(notJson, "hello");
        var otherKind = Path.Combine(_root, "other.json");
        File.WriteAllText(otherKind, """{"kind":"something-else","version":1}""");
        var tooBig = Path.Combine(_root, "big.json");
        File.WriteAllText(tooBig, new string(' ', 300 * 1024));
        var little = Path.Combine(_root, "little-over.json");
        File.WriteAllText(little, """{"kind":"face-look"}""" + new string(' ', 70 * 1024));
        var inUse = Path.Combine(_root, "busy.json");
        File.WriteAllText(inUse, FaceLookPresets.Create("Glam")!.ToJson());

        Assert.False(FaceLookFiles.TryRead(notJson, out var look, out var problem));
        Assert.Null(look);
        Assert.Equal(FaceLookWords.FileNotALook, problem);
        Assert.False(FaceLookFiles.TryRead(otherKind, out _, out problem));
        Assert.Equal(FaceLookWords.FileNotALook, problem);
        Assert.False(FaceLookFiles.TryRead(tooBig, out _, out problem));
        Assert.Equal(FaceLookWords.FileTooBig, problem);
        Assert.False(FaceLookFiles.TryRead(little, out _, out problem));
        Assert.Equal(FaceLookWords.FileTooBig, problem);
        Assert.False(FaceLookFiles.TryRead(Path.Combine(_root, "gone.json"), out _, out problem));
        Assert.Equal(FaceLookWords.FileMissing, problem);

        using (new FileStream(inUse, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(FaceLookFiles.TryRead(inUse, out _, out problem));
            Assert.Equal(FaceLookWords.FileCantOpen, problem);
        }
    }

    [Theory]
    [InlineData("Date night", "Date night.json")]
    [InlineData("A/B: what?", "A B what.json")]
    [InlineData("Ends with dots...", "Ends with dots.json")]
    [InlineData("", "My look.json")]
    [InlineData("???", "My look.json")]
    public void The_suggested_file_name_is_one_Windows_allows(string name, string expected)
    {
        var look = new FaceLook { Name = name };

        var suggested = FaceLookFiles.SuggestedFileName(look);

        Assert.Equal(expected, suggested);
        Assert.Equal(-1, suggested.IndexOfAny(Path.GetInvalidFileNameChars()));
    }

    [Theory]
    [InlineData("CON", "My CON.json")]
    [InlineData("nul", "My nul.json")]
    [InlineData("Com1", "My Com1.json")]
    [InlineData("LPT9", "My LPT9.json")]
    [InlineData("COM\u00B2", "My COM\u00B2.json")]
    [InlineData("con.txt", "My con.txt.json")]
    [InlineData("NUL.tar.gz", "My NUL.tar.gz.json")]
    [InlineData("CON...", "My CON.json")]
    public void A_name_Windows_keeps_for_itself_gets_a_word_in_front(string name, string expected) =>
        Assert.Equal(expected, FaceLookFiles.SuggestedFileName(new FaceLook { Name = name }));

    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("Aux1")]
    [InlineData("My CON")]
    public void A_name_that_only_looks_like_one_is_left_alone(string name) =>
        Assert.Equal(name + ".json", FaceLookFiles.SuggestedFileName(new FaceLook { Name = name }));
}
