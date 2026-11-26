using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using static StreamStudio.Core.Tests.Layouts.SavedLayoutMathTests;

namespace StreamStudio.Core.Tests.Layouts;

public sealed class LayoutLibraryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 20, 0, 0, TimeSpan.FromHours(-7));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-layouts-" + Guid.NewGuid().ToString("N"));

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
    public void SavedLayoutsComeBackAfterARestart()
    {
        var first = Open();
        var changed = 0;
        first.Changed += (_, _) => changed++;

        var saved = first.Save(Layout("Just chatting", "Cam", 1440, 810))!;
        first.Save(Layout("Gaming", "Game", 0, 0));

        Assert.Equal(2, changed);
        var reopened = Open();
        Assert.Null(reopened.LoadWarning);
        Assert.Equal(["Just chatting", "Gaming"], reopened.Layouts.Select(l => l.Name));
        var item = Assert.Single(reopened.Layouts[0].Items);
        Assert.Equal(saved.Id, reopened.Layouts[0].Id);
        Assert.Equal(("Cam", ObsSourceKind.Camera, 1440d, 810d, ObsFitMode.Free), (item.SourceName, item.Kind, item.X, item.Y, item.Fit));
        using var json = JsonDocument.Parse(File.ReadAllBytes(AppPaths.ForRoot(_root).LayoutsFile));
        var stored = json.RootElement.GetProperty("layouts")[0].GetProperty("items")[0];
        Assert.Equal("Free", stored.GetProperty("fit").GetString(), ignoreCase: true);
        Assert.Equal("Camera", stored.GetProperty("kind").GetString(), ignoreCase: true);
    }

    [Fact]
    public void SavingWithTheSameNameReplacesItInPlace()
    {
        var library = Open();
        var original = library.Save(Layout("Just chatting", "Cam", 0, 0))!;
        library.Save(Layout("Gaming", "Game", 0, 0));

        var replaced = library.Save(Layout("just CHATTING", "Cam", 100, 100))!;

        Assert.Equal(original.Id, replaced.Id);
        Assert.Equal(["just CHATTING", "Gaming"], library.Layouts.Select(l => l.Name));
        Assert.Equal(100, library.Layouts[0].Items[0].X);
        Assert.True(library.NameExists(" Just  chatting "));
    }

    [Fact]
    public void RenamingRefusesANameThatIsAlreadyUsed()
    {
        var library = Open();
        var a = library.Save(Layout("A", "Cam", 0, 0))!;
        library.Save(Layout("B", "Cam", 0, 0));

        Assert.False(library.Rename(a.Id, "b"));
        Assert.True(library.Rename(a.Id, "a"));
        Assert.True(library.Rename(a.Id, "  Starting   soon "));
        Assert.False(library.Rename("missing", "C"));
        Assert.Equal(["Starting soon", "B"], Open().Layouts.Select(l => l.Name));
    }

    [Fact]
    public void ADeletedLayoutCanBePutBack()
    {
        var library = Open();
        library.Save(Layout("A", "Cam", 0, 0));
        var b = library.Save(Layout("B", "Cam", 0, 0))!;
        library.Save(Layout("C", "Cam", 0, 0));

        var removed = library.Remove(b.Id);
        Assert.Equal(1, removed?.Index);
        Assert.Null(library.Remove(b.Id));
        library.Save(Layout("B", "Game", 0, 0));

        library.Restore(removed!.Value.Layout, removed.Value.Index);

        Assert.Equal(["A", "B (2)", "C", "B"], Open().Layouts.Select(l => l.Name));
        Assert.Equal(b.Id, library.Layouts[1].Id);
    }

    [Fact]
    public void ALayoutWithNothingInItIsNotSaved()
    {
        var library = Open();

        Assert.Null(library.Save(new SavedLayout { Name = "Empty" }));
        Assert.Empty(library.Layouts);
        Assert.False(File.Exists(AppPaths.ForRoot(_root).LayoutsFile));
    }

    [Fact]
    public void AFullLibraryStillReplacesButDoesNotAdd()
    {
        var library = Open();
        for (var i = 0; i < LayoutLibrary.MaxLayouts; i++) library.Save(Layout($"Layout {i}", "Cam", i, 0));

        Assert.True(library.IsFull);
        Assert.Null(library.Save(Layout("One more", "Cam", 0, 0)));
        Assert.NotNull(library.Save(Layout("Layout 5", "Cam", 5, 5)));
        Assert.Equal(LayoutLibrary.MaxLayouts, library.Layouts.Count);
        Assert.Equal("Layout 0", library.Layouts[0].Name);
    }

    [Fact]
    public void ADamagedFileIsReportedInPlainWords()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        File.WriteAllText(paths.LayoutsFile, "{ not json");

        var library = Open();

        Assert.Empty(library.Layouts);
        Assert.StartsWith("Your saved layouts file was damaged", library.LoadWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void OddValuesInTheFileAreTidiedWhenLoading()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var state = new LayoutLibraryState
        {
            Layouts =
            [
                new SavedLayout { Id = "same", Name = "  ", CanvasWidth = 0, Items = [new SavedLayoutItem { SourceName = "Cam", Width = -5, Rotation = 400, Fit = ObsFitMode.Other, CropLeft = 3, BoxAlignment = 0x10 | ObsAlignment.TopLeft }] },
                new SavedLayout { Id = "same", Name = "My layout", Items = [new SavedLayoutItem { SourceName = "Game", Width = 10, Height = 10, BoxAlignment = ObsAlignment.Left | ObsAlignment.Right | ObsAlignment.Bottom }] },
                new SavedLayout { Id = "empty", Name = "Nothing", Items = [] },
            ],
        };
        File.WriteAllText(paths.LayoutsFile, JsonSerializer.Serialize(state, StudioJson.File));

        var library = Open();

        Assert.Equal(["My layout", "My layout (2)"], library.Layouts.Select(l => l.Name));
        Assert.NotEqual(library.Layouts[0].Id, library.Layouts[1].Id);
        var odd = library.Layouts[0];
        Assert.Equal(1920, odd.CanvasWidth);
        var item = Assert.Single(odd.Items);
        Assert.Equal((1d, 40d, ObsFitMode.Fit, 1d), (item.Width, item.Rotation, item.Fit, item.CropLeft));
        Assert.Equal(ObsAlignment.TopLeft, item.BoxAlignment);
        Assert.Equal(ObsAlignment.Bottom, library.Layouts[1].Items[0].BoxAlignment);
    }

    [Fact]
    public void ACapturedSceneSurvivesTheFile()
    {
        var scene = Scene(
            Item(2, "Cam", ObsSourceKind.Camera, Box(1440, 810, 480, 270) with { CropLeft = 192 }),
            Item(1, "Game", ObsSourceKind.Game, ObsLayoutMath.ApplyPreset(Plain(1920, 1080), ObsLayoutPreset.Fit, 1920, 1080)));
        Open().Save(SavedLayoutMath.Capture("Round trip", scene, 1920, 1080, Now)!);

        var reloaded = Assert.Single(Open().Layouts);

        Assert.Equal(Now, reloaded.SavedAt);
        Assert.True(SavedLayoutMath.Apply(reloaded, scene, [], 1920, 1080, true).IsEmpty);
    }

    [Fact]
    public void A_change_that_changes_nothing_writes_nothing_and_tells_no_one()
    {
        var library = Open();
        var a = library.Save(Layout("A", "Cam", 0, 0))!;
        File.Delete(AppPaths.ForRoot(_root).LayoutsFile);
        var changed = 0;
        library.Changed += (_, _) => changed++;

        Assert.True(library.Rename(a.Id, "A"));
        Assert.Null(library.Remove("missing"));
        library.Restore(a, 0);

        Assert.Equal(0, changed);
        Assert.False(File.Exists(AppPaths.ForRoot(_root).LayoutsFile));
        Assert.Equal(["A"], library.Layouts.Select(l => l.Name));
    }

    [Fact]
    public void A_layout_that_cannot_be_written_stays_and_is_written_with_the_next_change()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        Directory.CreateDirectory(paths.LayoutsFile);
        var library = Open();
        var changed = 0;
        library.Changed += (_, _) => changed++;

        Assert.NotNull(library.Save(Layout("A", "Cam", 0, 0)));
        Assert.Equal(1, changed);
        Assert.Equal(["A"], library.Layouts.Select(l => l.Name));

        Directory.Delete(paths.LayoutsFile);
        library.Save(Layout("B", "Cam", 0, 0));

        Assert.Equal(["A", "B"], Open().Layouts.Select(l => l.Name));
    }

    private LayoutLibrary Open()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        return new LayoutLibrary(paths, NullLogger<LayoutLibrary>.Instance);
    }

    private static SavedLayout Layout(string name, string source, double x, double y) => new()
    {
        Name = name,
        SavedAt = Now,
        Items =
        [
            new SavedLayoutItem
            {
                SourceName = source,
                Kind = source == "Cam" ? ObsSourceKind.Camera : ObsSourceKind.Game,
                X = x,
                Y = y,
                Width = 480,
                Height = 270,
            },
        ],
    };
}
