using System.Security.Cryptography;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Sends one local file to the library. The local file is never changed or removed, and nothing here blocks
/// recording or exporting: a failed upload just leaves the file where it was.</summary>
public sealed class CloudUploader(ICloudLibraryApi api, IBlockTransport transport, TimeProvider clock)
{
    private static readonly TimeSpan RefreshBefore = TimeSpan.FromMinutes(5);

    /// <param name="existingAssetId">The ID from an earlier, interrupted try. The upload carries on and sends only what is missing.</param>
    /// <param name="progress">Bytes sent so far.</param>
    public async Task<CloudAsset> UploadAsync(CloudUploadCandidate file, string? existingAssetId, IProgress<long>? progress,
        Action<string>? assetStarted, CancellationToken cancellationToken)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CloudLibraryException(CloudProblemKind.Busy, "That file can't be read right now.");
        }

        await using (stream)
        {
            if (stream.Length != file.Bytes)
                throw new CloudLibraryException(CloudProblemKind.Busy, "That file changed. Try again when it has finished.");

            // A finished upload may only be missing its last step.
            if (existingAssetId is not null && await TryCompleteAsync(existingAssetId, cancellationToken) is { } done) return done;

            var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
            var started = await api.StartUploadAsync(new StartUploadRequest
            {
                Kind = file.Kind,
                Role = file.Role,
                Name = file.Name,
                MimeType = file.MimeType,
                Bytes = file.Bytes,
                Sha256 = sha256
            }, cancellationToken);
            assetStarted?.Invoke(started.Asset.AssetId);
            if (started.Grant is null) return started.Asset;

            var grant = started.Grant;
            var blockCount = (int)((file.Bytes + CloudLibraryRules.BlockBytes - 1) / CloudLibraryRules.BlockBytes);
            var staged = await transport.StagedAsync(CloudGrantUrl.Require(grant.Url), cancellationToken);
            var ids = new List<string>(blockCount);
            var buffer = new byte[CloudLibraryRules.BlockBytes];
            long sent = 0;

            for (var index = 0; index < blockCount; index++)
            {
                var id = BlockId(index);
                ids.Add(id);
                var length = (int)Math.Min(CloudLibraryRules.BlockBytes, file.Bytes - (long)index * CloudLibraryRules.BlockBytes);
                stream.Position = (long)index * CloudLibraryRules.BlockBytes;

                // A block already on the server is only trusted when it is the right size for its place.
                if (staged.TryGetValue(id, out var size) && size == length)
                {
                    sent += length;
                    progress?.Report(sent);
                    continue;
                }

                await stream.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken);
                if (grant.ExpiresAt - clock.GetUtcNow() < RefreshBefore)
                {
                    grant = await api.RefreshUploadGrantAsync(started.Asset.AssetId, cancellationToken);
                }

                await transport.StageAsync(CloudGrantUrl.Require(grant.Url), id, buffer.AsMemory(0, length), cancellationToken);
                sent += length;
                progress?.Report(sent);
            }

            if (stream.Length != file.Bytes)
                throw new CloudLibraryException(CloudProblemKind.Busy, "That file changed while it was being sent. Try again.");

            await transport.CommitAsync(CloudGrantUrl.Require(grant.Url), ids, file.MimeType, cancellationToken);
            return await api.CompleteUploadAsync(started.Asset.AssetId, cancellationToken);
        }
    }

    private async Task<CloudAsset?> TryCompleteAsync(string assetId, CancellationToken cancellationToken)
    {
        try
        {
            return await api.CompleteUploadAsync(assetId, cancellationToken);
        }
        catch (CloudLibraryException ex) when (ex.Kind is CloudProblemKind.NotReady or CloudProblemKind.NotFound or CloudProblemKind.Invalid)
        {
            return null;
        }
    }

    internal static string BlockId(int index) =>
        Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(index.ToString("D8")));
}
