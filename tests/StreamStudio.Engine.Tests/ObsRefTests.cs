using StreamStudio.Engine.Frontend;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The references the engine owns. These tests never load libobs, so a reference that tried to let go of a handle
/// here would throw: only null ones are let go of.
/// </summary>
public sealed class ObsRefTests
{
    [Fact]
    public void A_reference_reads_as_its_handle()
    {
        var source = new SourceRef(42);
        nint handle = source;

        Assert.Equal((nint)42, handle);
        Assert.Equal((nint)42, source.Handle);
        Assert.False(source.IsNull);
        Assert.True(new SceneItemRef(0).IsNull);
        Assert.True(default(DataRef).IsNull);
    }

    [Fact]
    public void Letting_go_of_a_null_reference_does_nothing()
    {
        new SourceRef(0).Dispose();
        new DataRef(0).Dispose();
        new ArrayRef(0).Dispose();
        new SceneRef(0).Dispose();
        new SceneItemRef(0).Dispose();
        default(SourceRef).Dispose();
    }

    [Fact]
    public void Letting_go_of_a_list_lets_go_of_each_reference_and_empties_it()
    {
        var sources = new List<SourceRef> { new(0), default };
        var items = new List<SceneItemRef> { new(0) };

        ObsEnum.DisposeAll(sources);
        ObsEnum.DisposeAll(items);
        ObsEnum.DisposeAll(items);

        Assert.Empty(sources);
        Assert.Empty(items);
    }
}
