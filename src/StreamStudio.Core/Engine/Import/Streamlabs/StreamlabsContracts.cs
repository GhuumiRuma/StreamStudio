using System.Text.Json.Nodes;

namespace StreamStudio.Core.Engine.Import.Streamlabs;

/// <summary>One of her Streamlabs Desktop scene collections.</summary>
/// <param name="Id">Streamlabs' id for it (its file is "&lt;id&gt;.json").</param>
/// <param name="Name">The name she sees in Streamlabs.</param>
/// <param name="Modified">When Streamlabs last saved it, when known.</param>
/// <param name="IsActive">Whether it's the one Streamlabs has open.</param>
public sealed record StreamlabsCollectionInfo(string Id, string Name, DateTimeOffset? Modified, bool IsActive);

/// <summary>A Streamlabs collection turned into an OBS-style scene collection, ready for the usual import checks.</summary>
/// <param name="ObsCollection">The scenes and sources in OBS's scene collection format, already scaled to the canvas asked for.</param>
/// <param name="CollectionName">The name she sees in Streamlabs.</param>
/// <param name="SourceCanvasWidth">Streamlabs' canvas width (her layouts were made for this size).</param>
/// <param name="SourceCanvasHeight">Streamlabs' canvas height.</param>
/// <param name="Notes">What changed or didn't come across, in plain words. Never contains a web address.</param>
public sealed record StreamlabsConversion(
    JsonObject ObsCollection,
    string CollectionName,
    int SourceCanvasWidth,
    int SourceCanvasHeight,
    IReadOnlyList<ObsImportNote> Notes);

/// <summary>
/// Reads Streamlabs Desktop's scene collections. Read-only: her Streamlabs files are opened for reading with sharing,
/// never written, and nothing in them is logged.
/// </summary>
public interface IStreamlabsScenes
{
    /// <summary>Her Streamlabs scene collections, active one first; empty when Streamlabs Desktop isn't set up on this PC.</summary>
    IReadOnlyList<StreamlabsCollectionInfo> ListCollections();

    /// <summary>The collection Stream Studio suggests: the active one, else the newest. Null when there are none.</summary>
    StreamlabsCollectionInfo? DefaultCollection();

    /// <summary>
    /// Reads one collection and turns it into an OBS-style scene collection whose positions are scaled to a
    /// <paramref name="canvasWidth"/> x <paramref name="canvasHeight"/> canvas. Null when it can't be read.
    /// </summary>
    StreamlabsConversion? Convert(string collectionId, int canvasWidth, int canvasHeight);
}
