using System.Security.Cryptography;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Fetches one library file into a folder the caller chose, checks it is exactly what was stored, and hands back its
/// path. The caller then imports it through the normal checks (for example <c>IMediaLibrary.ImportAsync</c>); a downloaded
/// file is never used straight from here.</summary>
public sealed class CloudDownloader(ICloudLibraryApi api, HttpClient blobHttp)
{
    /// <summary>A client with no redirects, no cookies and no sign-in header, for reading from a signed address.</summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

    public async Task<string> DownloadAsync(CloudAsset asset, string folder, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (asset.State != CloudAssetState.Committed || !CloudLibraryRules.IsAssetId(asset.AssetId) || !CloudLibraryRules.IsSha256(asset.Sha256))
            throw new CloudLibraryException(CloudProblemKind.NotReady, "That file isn't ready to download.");

        var grant = await api.DownloadGrantAsync(asset.AssetId, cancellationToken);
        var address = CloudGrantUrl.Require(grant.Url);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.partial");

        try
        {
            using var response = await blobHttp.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new CloudLibraryException(CloudProblemKind.Unavailable, "The file couldn't be downloaded. Try again later.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > asset.Bytes) throw Mismatch();
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report(total);
                }
            }

            if (total != asset.Bytes || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), asset.Sha256, StringComparison.Ordinal))
                throw Mismatch();
            return path;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private static CloudLibraryException Mismatch() =>
        new(CloudProblemKind.Invalid, "The downloaded file doesn't match what was stored, so it was thrown away.");

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; a leftover .partial is in the caller's temp folder.
        }
    }
}
