using Microsoft.Extensions.Logging;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>
/// Deleting a saved stream clip as one undoable change. The clip moves into a trash folder next to it, so undo gets the very
/// same file back. It is deleted for good only once no undo or redo entry needs it.
/// </summary>
public sealed class ClipChanges(IUndoHistory history, ILogger<ClipChanges> logger, string? clipsFolder = null)
{
    public const string Area = HistoryAreas.Clips;
    public const string FilePrefix = "clip:";
    public const string TrashFolderName = ".trash";

    // What was deleted last time is gone for good now: undo history doesn't survive a restart.
    private readonly bool _trashEmptied = EmptyTrash(clipsFolder, logger);

    private static bool EmptyTrash(string? folder, ILogger logger)
    {
        if (folder is null) return false;
        try
        {
            var trash = Path.Combine(folder, TrashFolderName);
            if (Directory.Exists(trash)) Directory.Delete(trash, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The clips trash couldn't be emptied.");
        }

        return true;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _trashedAs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True while the history still holds the delete of the clip at this path, so Undo could bring it back.</summary>
    public bool CanBringBack(string? path) =>
        path is not null && _trashedAs.TryGetValue(path, out var id) && history.IsFileReferenced(FilePrefix + id);

    /// <summary>Moves the clip to the trash. Returns false when the file isn't there or can't be moved.</summary>
    public bool Delete(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        var folder = Path.GetDirectoryName(path)!;
        var trashId = Guid.NewGuid().ToString("N");
        var trashFolder = Path.Combine(folder, TrashFolderName);
        var trashPath = Path.Combine(trashFolder, trashId + Path.GetExtension(path));
        try
        {
            var created = Directory.CreateDirectory(trashFolder);
            created.Attributes |= FileAttributes.Hidden;
            File.Move(path, trashPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't move a clip to the trash.");
            return false;
        }

        _trashedAs[path] = trashId;
        history.Record(new DelegateEntry(HistoryWords.DeletedClip(Path.GetFileNameWithoutExtension(path)), Area,
            ct => PutBack(trashPath, path),
            ct => Trash(path, trashPath),
            files: [FilePrefix + trashId],
            left: () => Discard(trashId, trashPath)));
        return true;
    }

    private static Task PutBack(string trashPath, string path)
    {
        if (File.Exists(path)) throw new HistoryBlockedException(HistoryWords.ClipNameTaken);
        if (!File.Exists(trashPath)) throw new HistoryCannotApplyException(HistoryWords.ClipGone);
        try { File.Move(trashPath, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new HistoryBlockedException(HistoryWords.ClipBusy); }
        return Task.CompletedTask;
    }

    private static Task Trash(string path, string trashPath)
    {
        if (File.Exists(trashPath)) return Task.CompletedTask;
        if (!File.Exists(path)) throw new HistoryCannotApplyException(HistoryWords.ClipGone);
        try { File.Move(path, trashPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new HistoryBlockedException(HistoryWords.ClipBusy); }
        return Task.CompletedTask;
    }

    private void Discard(string trashId, string trashPath)
    {
        if (history.IsFileReferenced(FilePrefix + trashId)) return;
        try { File.Delete(trashPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "A deleted clip is still in the trash folder; it is removed later.");
        }
    }
}
