using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Storage;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>"My looks": saved by name, kept in face-looks.json and still there after a restart.</summary>
public sealed class FaceLookLibraryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 20, 0, 0, TimeSpan.FromHours(-7));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-face-looks-" + Guid.NewGuid().ToString("N"));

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
    public void SavedLooksComeBackAfterARestart()
    {
        var first = Open();
        var changed = 0;
        first.Changed += (_, _) => changed++;

        var saved = first.Save(Look("Date night", "Glam"))!;
        first.Save(Look("Streaming", "Studio"));

        Assert.Equal(2, changed);
        var reopened = Open();
        Assert.Null(reopened.LoadWarning);
        Assert.Equal(["Date night", "Streaming"], reopened.Looks.Select(l => l.Name));
        Assert.Equal(saved.Id, reopened.Looks[0].Id);
        Assert.Equal(Now, reopened.Looks[0].SavedAt);
        var look = reopened.Looks[0].ToLook();
        Assert.Equal("Date night", look.Name);
        Assert.True(look.SameSettingsAs(FaceLookPresets.Create("Glam")!));
    }

    [Fact]
    public void TheFileHoldsEachLookAsALookNotAsAnEscapedString()
    {
        Open().Save(Look("Date night", "Glam"));

        using var json = JsonDocument.Parse(File.ReadAllBytes(AppPaths.ForRoot(_root).FaceLooksFile));
        Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
        var stored = json.RootElement.GetProperty("looks")[0].GetProperty("look");
        Assert.Equal(JsonValueKind.Object, stored.ValueKind);
        Assert.Equal("face-look", stored.GetProperty("kind").GetString());
        Assert.Equal("Date night", stored.GetProperty("name").GetString());
    }

    [Fact]
    public void SavingWithTheSameNameReplacesItInPlace()
    {
        var library = Open();
        var original = library.Save(Look("Date night", "Glam"))!;
        library.Save(Look("Streaming", "Studio"));

        var replaced = library.Save(Look("date NIGHT", "Natural"))!;

        Assert.Equal(original.Id, replaced.Id);
        Assert.Equal(["date NIGHT", "Streaming"], library.Looks.Select(l => l.Name));
        Assert.True(library.Looks[0].ToLook().SameSettingsAs(FaceLookPresets.Create("Natural")!));
        Assert.True(library.NameExists(" Date   night "));
        Assert.False(library.NameExists("Date"));
    }

    [Fact]
    public void AddingKeepsBothAndNumbersTheSecond()
    {
        var library = Open();

        var first = library.Add(Look("Glam", "Glam"))!;
        var second = library.Add(Look("glam", "Natural"))!;
        var third = library.Add(Look("Glam", "Studio"))!;

        Assert.Equal(["Glam", "glam (2)", "Glam (3)"], library.Looks.Select(l => l.Name));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("glam (2)", FaceLook.ParseOrDefault(second.LookJson).Name);
        Assert.Equal("Glam (3)", third.ToLook().Name);
        Assert.True(third.ToLook().SameSettingsAs(FaceLookPresets.Create("Studio")!));
    }

    [Fact]
    public void NamesAreTidiedWhenSaved()
    {
        var library = Open();
        var nameless = FaceLookPresets.Create("Natural")!;
        nameless.Name = "";

        var unnamed = library.Save(nameless)!;
        var spaced = library.Save(Look("  Spaced   out  ", "Glam"))!;
        var long80 = library.Save(Look(new string('x', 80), "Studio"))!;

        Assert.Equal("My look", unnamed.Name);
        Assert.Equal("My look", FaceLook.ParseOrDefault(unnamed.LookJson).Name);
        Assert.Equal("Spaced out", spaced.Name);
        Assert.Equal(FaceLook.MaxNameLength, long80.Name.Length);
        Assert.Equal(unnamed.Id, library.Save(nameless)!.Id);
    }

    [Fact]
    public void ASavedLookIsACopyThatLaterChangesDoNotTouch()
    {
        var library = Open();
        var look = Look("Mine", "Glam");

        library.Save(look);
        look.SetOn("lips", false);
        look.Intensity = 0.1;

        Assert.True(library.Looks[0].ToLook().SameSettingsAs(FaceLookPresets.Create("Glam")!));
        var handedOut = library.Looks[0].ToLook();
        handedOut.Intensity = 0;
        Assert.Equal(1, library.Looks[0].ToLook().Intensity);
    }

    [Fact]
    public void RenamingRefusesANameThatIsAlreadyUsed()
    {
        var library = Open();
        var a = library.Save(Look("A", "Glam"))!;
        library.Save(Look("B", "Studio"));
        var changed = 0;
        library.Changed += (_, _) => changed++;

        Assert.False(library.Rename(a.Id, "b"));
        Assert.False(library.Rename("missing", "C"));
        Assert.True(library.Rename(a.Id, "A"));
        Assert.Equal(0, changed);
        Assert.True(library.Rename(a.Id, "  Starting   soon "));
        Assert.Equal(1, changed);

        var reopened = Open();
        Assert.Equal(["Starting soon", "B"], reopened.Looks.Select(l => l.Name));
        Assert.Equal("Starting soon", FaceLook.ParseOrDefault(reopened.Looks[0].LookJson).Name);
        Assert.True(reopened.Looks[0].ToLook().SameSettingsAs(FaceLookPresets.Create("Glam")!));
    }

    [Fact]
    public void ADeletedLookCanBePutBack()
    {
        var library = Open();
        library.Save(Look("A", "Glam"));
        var b = library.Save(Look("B", "Studio"))!;
        library.Save(Look("C", "Natural"));

        var removed = library.Remove(b.Id);
        Assert.True(removed.HasValue);
        var (gone, index) = removed.Value;
        Assert.Equal(1, index);
        Assert.Null(library.Remove(b.Id));
        library.Save(Look("B", "Everyday"));

        library.Restore(gone, index);

        Assert.Equal(["A", "B (2)", "C", "B"], Open().Looks.Select(l => l.Name));
        Assert.Equal(b.Id, library.Looks[1].Id);
        Assert.True(library.Looks[1].ToLook().SameSettingsAs(FaceLookPresets.Create("Studio")!));
        Assert.Equal("B (2)", FaceLook.ParseOrDefault(library.Looks[1].LookJson).Name);

        library.Restore(gone, 0);
        Assert.Equal(4, library.Looks.Count);
    }

    [Fact]
    public void AFullLibraryStillReplacesButDoesNotAdd()
    {
        var library = Open();
        for (var i = 0; i < FaceLookLibrary.MaxLooks; i++) library.Save(Look($"Look {i}", "Natural"));

        Assert.True(library.IsFull);
        Assert.Null(library.Save(Look("One more", "Glam")));
        Assert.Null(library.Add(Look("One more", "Glam")));
        Assert.NotNull(library.Save(Look("Look 5", "Glam")));
        Assert.Equal(FaceLookLibrary.MaxLooks, library.Looks.Count);
        Assert.Equal("Look 0", library.Looks[0].Name);
    }

    [Fact]
    public void LooksCanBeSavedFromSeveralThreadsAtOnce()
    {
        var library = Open();

        Parallel.For(0, 30, i => library.Save(Look($"Look {i}", "Natural")));

        Assert.Equal(30, library.Looks.Count);
        Assert.Equal(30, Open().Looks.Count);
    }

    [Fact]
    public void ADamagedFileIsReportedInPlainWords()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        File.WriteAllText(paths.FaceLooksFile, "{ not json");

        var library = Open();

        Assert.Empty(library.Looks);
        Assert.StartsWith("Your saved looks file was damaged", library.LoadWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void OddEntriesInTheFileAreTidiedOrLeftOutWhenLoading()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var good = Look("Fresh", "Studio").ToJson();
        var state = new FaceLookLibraryState
        {
            Looks =
            [
                new SavedFaceLook { Id = "same", Name = "  ", LookJson = good },
                new SavedFaceLook { Id = "same", Name = "fresh", LookJson = good },
                new SavedFaceLook { Id = "", Name = new string('x', 80), LookJson = good },
                new SavedFaceLook { Id = "wrong", Name = "Not a look", LookJson = """{"kind":"something-else"}""" },
                new SavedFaceLook { Id = "empty", Name = "Nothing", LookJson = "" },
            ],
        };
        File.WriteAllText(paths.FaceLooksFile, JsonSerializer.Serialize(state, StudioJson.File));

        var library = Open();

        Assert.Equal(["Fresh", "fresh (2)", new string('x', FaceLook.MaxNameLength)], library.Looks.Select(l => l.Name));
        Assert.Equal(3, library.Looks.Select(l => l.Id).Distinct().Count());
        Assert.All(library.Looks, entry => Assert.Equal(entry.Name, FaceLook.ParseOrDefault(entry.LookJson).Name));
        Assert.Equal("Some of your saved looks couldn't be read, so they were left out.", library.LoadWarning);
    }

    [Fact]
    public void A_change_that_changes_nothing_writes_nothing_and_tells_no_one()
    {
        var library = Open();
        var a = library.Save(Look("A", "Glam"))!;
        File.Delete(AppPaths.ForRoot(_root).FaceLooksFile);
        var changed = 0;
        library.Changed += (_, _) => changed++;

        Assert.Null(library.Remove("missing"));
        library.Restore(a, 0);
        Assert.True(library.Rename(a.Id, "A"));

        Assert.Equal(0, changed);
        Assert.False(File.Exists(AppPaths.ForRoot(_root).FaceLooksFile));
        Assert.Equal(["A"], library.Looks.Select(l => l.Name));
    }

    [Fact]
    public void A_look_that_cannot_be_written_stays_and_is_written_with_the_next_change()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        Directory.CreateDirectory(paths.FaceLooksFile);
        var library = Open();
        var changed = 0;
        library.Changed += (_, _) => changed++;

        Assert.NotNull(library.Save(Look("A", "Glam")));
        Assert.Equal(1, changed);
        Assert.Equal(["A"], library.Looks.Select(l => l.Name));

        Directory.Delete(paths.FaceLooksFile);
        library.Add(Look("B", "Studio"));

        Assert.Equal(["A", "B"], Open().Looks.Select(l => l.Name));
    }

    private FaceLookLibrary Open()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        return new FaceLookLibrary(paths, NullLogger<FaceLookLibrary>.Instance, new FakeTimeProvider(Now));
    }

    private static FaceLook Look(string name, string preset)
    {
        var look = FaceLookPresets.Create(preset)!;
        look.Name = name;
        return look;
    }
}
