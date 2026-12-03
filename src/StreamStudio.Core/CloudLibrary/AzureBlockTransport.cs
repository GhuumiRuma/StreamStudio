using Azure;
using Azure.Storage;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Sends blocks to Azure storage with the signed address. Each block carries its own MD5, which storage checks
/// on arrival, so a damaged block is refused instead of stored.</summary>
public sealed class AzureBlockTransport : IBlockTransport
{
    public async Task<IReadOnlyDictionary<string, long>> StagedAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            var list = await new BlockBlobClient(address).GetBlockListAsync(BlockListTypes.Uncommitted, cancellationToken: cancellationToken);
            return list.Value.UncommittedBlocks.ToDictionary(b => b.Name, b => (long)b.Size);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return new Dictionary<string, long>();
        }
        catch (RequestFailedException)
        {
            throw Unavailable();
        }
    }

    public async Task StageAsync(Uri address, string blockId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new MemoryStream(data.ToArray(), writable: false);
            await new BlockBlobClient(address).StageBlockAsync(blockId, content, new BlockBlobStageBlockOptions
            {
                TransferValidation = new UploadTransferValidationOptions { ChecksumAlgorithm = StorageChecksumAlgorithm.MD5 }
            }, cancellationToken);
        }
        catch (RequestFailedException)
        {
            throw Unavailable();
        }
    }

    public async Task CommitAsync(Uri address, IReadOnlyList<string> blockIds, string mimeType, CancellationToken cancellationToken)
    {
        try
        {
            await new BlockBlobClient(address).CommitBlockListAsync(blockIds, new CommitBlockListOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = mimeType }
            }, cancellationToken);
        }
        catch (RequestFailedException)
        {
            throw Unavailable();
        }
    }

    private static CloudLibraryException Unavailable() =>
        new(CloudProblemKind.Unavailable, "The file couldn't be sent to your library. It will carry on where it stopped next time.");
}
