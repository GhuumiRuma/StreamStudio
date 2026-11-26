using StreamStudio.Engine.Frontend;
using ArrayRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsDataArray>;
using DataRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsData>;
using SceneItemRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsSceneItem>;
using SceneRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsScene>;
using SourceRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsSource>;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The references the engine owns. These tests never load libobs, so a libobs reference that tried to let go of a
/// handle here would throw: only null ones are let go of, and <see cref="Counted"/> counts the rest.
/// </summary>
public sealed class ObsRefTests
{
    public ObsRefTests() => Counted.Released.Clear();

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
        default(ObsRef<Counted>).Dispose();

        Assert.Empty(Counted.Released);
    }

    [Fact]
    public void A_reference_is_let_go_of_each_time_it_is_disposed()
    {
        var reference = new ObsRef<Counted>(7);

        reference.Dispose();
        reference.Dispose();

        Assert.Equal([7, 7], Counted.Released);
    }

    [Fact]
    public void Letting_go_of_a_list_lets_go_of_each_reference_in_order_and_empties_it()
    {
        var counted = new RefList<ObsRef<Counted>> { new(3), new(0), new(1) };
        var sources = new RefList<SourceRef> { new(0), default };

        counted.Dispose();
        counted.Dispose();
        sources.Dispose();

        Assert.Equal([3, 1], Counted.Released);
        Assert.Empty(counted);
        Assert.Empty(sources);
    }

    /// <summary>A kind of reference that writes down what it lets go of.</summary>
    private readonly struct Counted : IObsReleaser
    {
        public static List<nint> Released { get; } = [];

        public static void Release(nint handle) => Released.Add(handle);
    }
}
