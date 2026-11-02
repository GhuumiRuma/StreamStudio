using System.Text.Json.Nodes;

namespace StreamStudio.Core.Engine.Import.Reimport;

public enum SceneImportOriginKind { Obs, Streamlabs }

public sealed record SceneImportOrigin(SceneImportOriginKind Kind, string Id, string DisplayName)
{
    public string Key => Kind + ":" + Id;
    public string AppName => Kind == SceneImportOriginKind.Obs ? "OBS" : "Streamlabs";
    public string Suffix => Kind == SceneImportOriginKind.Obs ? " (OBS)" : " (Streamlabs)";
}

public sealed record SceneImportCollectionOption(string Id, string Name, DateTimeOffset? Modified, bool IsDefault, string? Note);

public enum SceneImportChangeKind
{
    NewScene,
    ChangedScene,
    ChangedSource,
    RemovedScene,
    RenamedScene,
    Conflict,
    TikTokLayout,
}

public enum SceneImportChoiceKind
{
    KeepMine,
    UseTheirs,
    KeepBoth,
    RenameMine,
    RemoveMine,
}

public sealed record SceneImportChoice(SceneImportChoiceKind Kind, string Label);

public sealed record SceneImportChange(
    string Id,
    SceneImportChangeKind Kind,
    string Name,
    string Title,
    string Summary,
    string Preview,
    bool IsConflict,
    SceneImportChoiceKind DefaultChoice,
    IReadOnlyList<SceneImportChoice> Choices,
    string? MyName = null);

public sealed record SceneImportPlan(
    SceneImportOrigin Origin,
    JsonObject IncomingCollection,
    IReadOnlyList<SceneImportChange> Changes,
    IReadOnlyList<ObsImportNote> Notes,
    DateTimeOffset PreparedAt)
{
    public bool HasChanges => Changes.Count > 0;
}

public sealed record SceneImportApplyRequest(SceneImportPlan Plan, IReadOnlyDictionary<string, SceneImportChoiceKind> Choices);

public sealed record SceneImportResult(
    string Title,
    string Summary,
    int AppliedChanges,
    string? BackupPath,
    IReadOnlyList<string> Notes,
    bool CanUndo);

public sealed record SceneImportUndoState(string OriginName, string BackupPath, DateTimeOffset CreatedAt);

public interface ISceneImportBringOver
{
    SceneImportUndoState? LastUndo { get; }

    Task<IReadOnlyList<SceneImportCollectionOption>> ListObsCollectionsAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<SceneImportCollectionOption> ListStreamlabsCollections();

    Task<SceneImportPlan> PreviewObsAsync(string collectionId, CancellationToken cancellationToken = default);

    /// <summary>Compares a Streamlabs collection, resized to Stream Studio's canvas, with Stream Studio's scenes.</summary>
    Task<SceneImportPlan> PreviewStreamlabsAsync(string collectionId, CancellationToken cancellationToken = default);

    Task<SceneImportResult> ApplyAsync(SceneImportApplyRequest request, IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default);

    Task<SceneImportResult> UndoLastAsync(IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default);
}
