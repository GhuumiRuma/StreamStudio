using Microsoft.Extensions.Logging;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>What the sync is doing, in a form the screen can show. Messages are plain words.</summary>
public sealed record CloudSyncStatus(bool Busy, string? Current, long SentBytes, long TotalBytes, int Sent, int KeptHere, int BroughtBack, string? Message)
{
    public static CloudSyncStatus Idle { get; } = new(false, null, 0, 0, 0, 0, 0, null);
}

/// <summary>Sends the creator's own files to the library, and brings library files back. It only runs when asked.
/// A file the library turns down just stays on this PC, so recording, editing and exporting are never held up.</summary>
public sealed class CloudSyncService(
    AppPaths paths,
    CloudUploadEligibility eligibility,
    CloudUploader uploader,
    CloudDownloader downloader,
    ICloudLibraryApi api,
    IMediaLibrary media,
    CloudSyncJournal journal,
    ILogger<CloudSyncService> logger)
{
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Lock _gate = new();
    private CloudSyncStatus _status = CloudSyncStatus.Idle;

    public event EventHandler? Changed;

    public CloudSyncStatus Status
    {
        get { lock (_gate) return _status; }
    }

    /// <summary>The files this PC would send, in the order they would go.</summary>
    public IEnumerable<(string Path, CloudAssetRole Role)> Sources()
    {
        foreach (var file in Files(paths.StreamRecordingsDir, ".mp4")) yield return (file, CloudAssetRole.Recording);
        foreach (var file in Files(paths.StreamClipsDir, ".mp4")) yield return (file, CloudAssetRole.Clip);
        foreach (var file in Files(paths.RecordingLibraryDir, ".wav", ".mp3", ".ogg")) yield return (file, CloudAssetRole.Sound);
        foreach (var file in Files(paths.MediaDir, ".wav", ".mp3", ".ogg")) yield return (file, CloudAssetRole.Sound);
        foreach (var file in Files(paths.MediaDir, ".png", ".jpg", ".gif", ".webp", ".webm")) yield return (file, CloudAssetRole.Artwork);
    }

    /// <summary>Sends every file that hasn't been sent yet. Returns false when another sync is already running.</summary>
    public async Task<bool> SendAsync(CancellationToken cancellationToken)
    {
        if (!await _busy.WaitAsync(0, cancellationToken)) return false;
        try
        {
            Set(CloudSyncStatus.Idle with { Busy = true });
            var stop = await SendCoreAsync(cancellationToken);
            Set(Status with { Busy = false, Current = null, Message = stop });
            return true;
        }
        catch (OperationCanceledException)
        {
            Set(Status with { Busy = false, Current = null, Message = "Stopped." });
            throw;
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>Lets a file the library turned down be looked at again.</summary>
    public void Retry(string path) => journal.Forget(path);

    /// <summary>Brings back library files that aren't on this PC yet. Anything that doesn't pass the usual checks stays in the library only.</summary>
    public async Task<bool> BringBackAsync(CancellationToken cancellationToken)
    {
        if (!await _busy.WaitAsync(0, cancellationToken)) return false;
        try
        {
            Set(CloudSyncStatus.Idle with { Busy = true });
            string? message = null;
            try
            {
                var listing = await api.ListAsync(cancellationToken);
                foreach (var asset in listing.Assets.Where(a => a.State == CloudAssetState.Committed && !journal.Has(a.AssetId)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Set(Status with { Current = asset.Name, SentBytes = 0, TotalBytes = asset.Bytes });
                    if (await TryBringBackAsync(asset, cancellationToken)) Set(Status with { BroughtBack = Status.BroughtBack + 1 });
                }
            }
            catch (CloudLibraryException ex)
            {
                message = ex.Message;
            }

            Set(Status with { Busy = false, Current = null, Message = message });
            return true;
        }
        catch (OperationCanceledException)
        {
            Set(Status with { Busy = false, Current = null, Message = "Stopped." });
            throw;
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task<string?> SendCoreAsync(CancellationToken cancellationToken)
    {
        foreach (var (path, role) in Sources().ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (!info.Exists || journal.IsSettled(path, info.Length, info.LastWriteTimeUtc.Ticks)) continue;

            var candidate = eligibility.Check(path, role, out var problem);
            if (candidate is null)
            {
                if (problem != CloudUploadEligibility.StillWriting) KeepHere(path, info, problem);
                continue;
            }

            try
            {
                if (!await SendOneAsync(candidate, info, cancellationToken)) continue;
                Set(Status with { Sent = Status.Sent + 1 });
            }
            catch (CloudLibraryException ex) when (ex.Kind is CloudProblemKind.Invalid or CloudProblemKind.OverLimit)
            {
                KeepHere(path, info, ex.Message);
            }
            catch (CloudLibraryException ex) when (ex.Kind is CloudProblemKind.Busy or CloudProblemKind.NotReady)
            {
                logger.LogInformation("A file will be sent later: {Kind}", ex.Kind);
            }
            catch (CloudLibraryException ex)
            {
                // Signing in, permission or connection problems affect every file, so stop here and say why.
                return ex.Message;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogInformation("A file couldn't be read and will be tried again later.");
            }
        }

        return null;
    }

    private async Task<bool> SendOneAsync(CloudUploadCandidate file, FileInfo info, CancellationToken cancellationToken)
    {
        var modified = info.LastWriteTimeUtc.Ticks;
        var earlier = journal.Find(file.Path);
        var resume = earlier is { State: CloudSyncState.Sending } && earlier.Bytes == file.Bytes && earlier.ModifiedTicks == modified
            ? earlier.AssetId
            : null;

        for (var attempt = 0; ; attempt++)
        {
            Set(Status with { Current = file.Name, SentBytes = 0, TotalBytes = file.Bytes });
            string? assetId = resume;
            try
            {
                var asset = await uploader.UploadAsync(file, resume,
                    new Progress<long>(sent => Set(Status with { SentBytes = sent })),
                    id =>
                    {
                        assetId = id;
                        journal.Set(Entry(file.Path, file.Bytes, modified, CloudSyncState.Sending, id, null));
                    }, cancellationToken);

                // A file that changed while it was being sent isn't what was stored; it will be looked at again.
                info.Refresh();
                if (!info.Exists || info.Length != file.Bytes || info.LastWriteTimeUtc.Ticks != modified)
                {
                    journal.Forget(file.Path);
                    return false;
                }

                journal.Set(Entry(file.Path, file.Bytes, modified, CloudSyncState.Sent, asset.AssetId, null));
                return true;
            }
            catch (CloudLibraryException ex) when (ex.Kind == CloudProblemKind.NotFound && assetId is not null && attempt == 0)
            {
                // The library has let the earlier, half-finished try go. Start it again from the beginning.
                journal.Forget(file.Path);
                resume = null;
            }
        }
    }

    private async Task<bool> TryBringBackAsync(CloudAsset asset, CancellationToken cancellationToken)
    {
        string? downloaded = null;
        try
        {
            downloaded = await downloader.DownloadAsync(asset, paths.CloudDownloadsDir, new Progress<long>(n => Set(Status with { SentBytes = n })), cancellationToken);
            var placed = await PlaceAsync(asset, downloaded, cancellationToken);
            if (placed is null)
            {
                // Don't ask again; it stays in the library.
                journal.MarkBroughtBack(asset.AssetId);
                return false;
            }

            var info = new FileInfo(placed);
            journal.Set(Entry(placed, info.Length, info.LastWriteTimeUtc.Ticks, CloudSyncState.Sent, asset.AssetId, null));
            journal.MarkBroughtBack(asset.AssetId);
            return true;
        }
        catch (CloudLibraryException ex) when (ex.Kind is CloudProblemKind.Invalid or CloudProblemKind.NotReady or CloudProblemKind.NotFound)
        {
            logger.LogInformation("A library file couldn't be brought back: {Kind}", ex.Kind);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogInformation("A library file couldn't be saved on this PC.");
            return false;
        }
        finally
        {
            if (downloaded is not null) Common.SafeFile.TryDelete(downloaded);
        }
    }

    private async Task<string?> PlaceAsync(CloudAsset asset, string downloaded, CancellationToken cancellationToken)
    {
        switch (asset.Role)
        {
            case CloudAssetRole.Sound or CloudAssetRole.Artwork:
                var imported = await media.ImportFileAsync(downloaded, asset.Role == CloudAssetRole.Sound ? MediaKind.Audio : MediaKind.Image, cancellationToken);
                return imported.Success ? media.GetPath(imported.MediaId) : null;
            default:
                // Videos go back beside the others, under a name that can't collide with or overwrite anything.
                var folder = asset.Role == CloudAssetRole.Clip ? paths.StreamClipsDir : paths.StreamRecordingsDir;
                Directory.CreateDirectory(folder);
                var target = Path.Combine(folder, $"{SafeStem(asset.Name)} (from cloud {asset.AssetId[..8]}){(asset.MimeType == "video/webm" ? ".webm" : ".mp4")}");
                if (!PathGuard.IsUnder(target, folder)) return null;
                File.Move(downloaded, target, overwrite: false);
                return target;
        }
    }

    internal static string SafeStem(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name ?? "");
        var clean = new string([.. stem.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && !char.IsControl(c))]).Trim(' ', '.');
        if (clean.Length > 80) clean = clean[..80].TrimEnd(' ', '.');
        return clean.Length == 0 ? "Recording" : clean;
    }

    private void KeepHere(string path, FileInfo info, string? reason) =>
        journal.Set(Entry(path, info.Length, info.LastWriteTimeUtc.Ticks, CloudSyncState.KeptHere, null, reason));

    private static CloudSyncEntry Entry(string path, long bytes, long modified, CloudSyncState state, string? assetId, string? reason) =>
        new() { Path = path, Bytes = bytes, ModifiedTicks = modified, State = state, AssetId = assetId, Reason = reason };

    private static IEnumerable<string> Files(string folder, params string[] extensions)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Set(CloudSyncStatus next)
    {
        lock (_gate) _status = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
