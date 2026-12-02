using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class SavedLibraryModelTests : IDisposable
{
    private static readonly SavedNameWords Words = new("missing", "too long", "taken", count => $"full {count}");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-saved-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly LayoutLibrary _library;
    private readonly SavedLibraryModel<SavedLayout> _names;

    public SavedLibraryModelTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _paths.EnsureCreated();
        _library = new LayoutLibrary(_paths, NullLogger<LayoutLibrary>.Instance);
        _names = new(_library, SavedLayoutMath.CleanName, SavedLayoutMath.MaxNameLength, Words);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Each_menu_choice_reads_back_as_what_it_asks_for_and_other_keys_as_nothing()
    {
        var choices = SavedMenu.For("a:b").SelectMany(group => group).ToList();

        Assert.Equal(["Use it", "Rename…", "Delete"], choices.Select(c => c.Label));
        Assert.Equal(["use:a:b", "rename:a:b", "delete:a:b"], choices.Select(c => c.Key));
        Assert.Equal([(SavedPick.Use, "a:b"), (SavedPick.Rename, "a:b"), (SavedPick.Delete, "a:b")], choices.Select(c => SavedMenu.Read(c.Key)!.Value));
        Assert.Null(SavedMenu.Read("use"));
        Assert.Null(SavedMenu.Read("open:a"));
        Assert.Null(SavedMenu.Read("Use:a"));
    }

    [Fact]
    public void A_name_must_be_given_short_enough_and_not_be_another_ones()
    {
        var chat = Save("Chat spot");
        Save("Game");

        Assert.Equal("missing", _names.Check("   "));
        Assert.Equal("missing", _names.Check(null));
        Assert.Equal("too long", _names.Check(new string('a', SavedLayoutMath.MaxNameLength + 1)));
        Assert.Null(_names.Check("  " + new string('a', SavedLayoutMath.MaxNameLength) + "  "));
        Assert.Equal("taken", _names.Check("GAME", renamingId: chat.Id));
        Assert.Null(_names.Check("CHAT SPOT", renamingId: chat.Id));
        Assert.Null(_names.Check("Game"));
    }

    [Fact]
    public void A_full_library_takes_only_names_it_already_has()
    {
        for (var i = 0; i < LayoutLibrary.MaxLayouts; i++)
        {
            Save("Layout " + i);
        }

        Assert.Equal("full 100", _names.Check("Something new"));
        Assert.Null(_names.Check("layout 7"));
    }

    [Fact]
    public void Saving_under_a_name_she_has_replaces_that_one_whatever_its_case_and_spacing()
    {
        var chat = Save("Chat spot");

        Assert.Equal(chat.Id, _names.Replaced("  chat   SPOT ")?.Id);
        Assert.Null(_names.Replaced("Chat"));
    }

    [Fact]
    public void A_suggested_name_is_one_she_does_not_have_yet()
    {
        Assert.Equal("Chat spot", _names.UniqueName(" Chat  spot "));
        Save("Chat spot");
        Save("CHAT SPOT 2");
        Assert.Equal("Chat spot 3", _names.UniqueName("Chat spot"));

        var shortened = new string('a', SavedLayoutMath.MaxNameLength - 4);
        Assert.Equal(shortened, _names.UniqueName(new string('a', SavedLayoutMath.MaxNameLength)));
        Save(shortened);
        Assert.Equal(shortened + " 2", _names.UniqueName(new string('a', SavedLayoutMath.MaxNameLength)));
    }

    [Fact]
    public void A_look_name_with_nothing_left_once_tidied_is_missing()
    {
        var looks = new FaceLookLibrary(_paths, NullLogger<FaceLookLibrary>.Instance);
        var names = new SavedLibraryModel<SavedFaceLook>(looks, FaceLook.CleanName, FaceLook.MaxNameLength, Words);

        Assert.Equal("missing", names.Check("\u0001 \u0002"));
        Assert.Equal("too long", names.Check(new string('b', FaceLook.MaxNameLength + 1)));
        Assert.Null(names.Check("Glam"));
    }

    private SavedLayout Save(string name) =>
        _library.Save(new SavedLayout { Name = name, Items = [new SavedLayoutItem { SourceName = "Cam", Width = 480, Height = 270 }] })!;
}
