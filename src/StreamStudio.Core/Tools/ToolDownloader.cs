using System.IO.Compression;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Storage;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.Core.Tools;

/// <summary>Fetches the tools from their download links.</summary>
internal sealed class ToolDownloader(AppPaths paths, HttpClient http, ILogger logger, ToolVerifier verifier, ToolInstaller installer, Func<IReadOnlyList<GameCaptureFile>> gameCaptureFiles)
{
    private readonly AppPaths _paths = paths;
    private readonly HttpClient _http = http;
    private readonly ILogger _logger = logger;
    private readonly ToolVerifier _verifier = verifier;
    private readonly ToolInstaller _installer = installer;

    private IReadOnlyList<GameCaptureFile> GameCaptureFileSet => gameCaptureFiles();

    internal async Task DownloadAndInstallAsync(ToolPackage package, IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        _verifier.ThrowIfInUse(package);
        Directory.CreateDirectory(Path.Combine(_paths.ToolsDir, "downloads"));
        var partial = Path.Combine(_paths.ToolsDir, "downloads", package.Id + ".partial");
        try
        {
            progress?.Report(new ToolInstallProgress("Downloading " + package.DisplayName, 0, package.Length));
            using var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024, useAsync: true))
            {
                var buffer = new byte[128 * 1024];
                long done = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    done += read;
                    progress?.Report(new ToolInstallProgress("Downloading " + package.DisplayName, done, package.Length));
                }
            }

            await _installer.InstallFromZipAsync(package, partial, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AtomicFile.TryDelete(partial);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            throw new ToolFriendlyException($"Couldn't download {package.DisplayName} — check your internet connection and try again.", ex);
        }
        finally
        {
            AtomicFile.TryDelete(partial);
        }
    }

    /// <summary>
    /// Reads just the needed parts of the pinned OBS zip from the server (about 1 MB). If the server or a proxy won't
    /// send parts of files and the user asked, it downloads the whole zip instead, checks its fingerprint, and deletes it after.
    /// </summary>
    internal async Task FetchGameCaptureFilesAsync(ToolPackage package, string runtimeDirectory, bool allowFullDownload, CancellationToken cancellationToken)
    {
        try
        {
            await using var remote = new HttpRangeStream(_http, new Uri(package.Url), package.Length);
            using var archive = await ZipArchive.CreateAsync(remote, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
            var written = await GameCaptureFiles.InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFileSet, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Got game capture's files ({Count} written; {Kilobytes} KB downloaded in {Requests} requests).", written, remote.BytesFetched / 1024, remote.Requests);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (allowFullDownload && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            _logger.LogInformation(ex, "Couldn't fetch just game capture's files; downloading the whole engine package instead.");
        }

        _installer.CheckDisk(package.Length * 2);
        Directory.CreateDirectory(Path.Combine(_paths.ToolsDir, "downloads"));
        var partial = Path.Combine(_paths.ToolsDir, "downloads", package.Id + "-game-capture.partial");
        try
        {
            using (var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
                await input.CopyToAsync(output, 128 * 1024, cancellationToken).ConfigureAwait(false);
            }

            if (new FileInfo(partial).Length != package.Length || !string.Equals(await FileHash.Sha256Async(partial, cancellationToken).ConfigureAwait(false), package.ZipSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The engine package didn't match its fingerprint.");
            }

            using var archive = ZipFile.OpenRead(partial);
            var written = await GameCaptureFiles.InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFileSet, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Got game capture's files from the full engine package ({Count} written).", written);
        }
        finally
        {
            AtomicFile.TryDelete(partial);
        }
    }
}
