using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.Tests;

public sealed class AzureBlobStorageBrowserTests
{
    [Fact]
    public async Task Rename_uses_the_same_source_etag_for_copy_and_delete()
    {
        var container = new TestContainer();
        var sourceETag = new ETag("\"source\"");
        var source = container.Blob("old.txt", sourceETag);
        var destination = container.Blob("new.txt", new ETag("\"destination\""));
        destination.CopyOperation = new TestCopyOperation("copy-1");
        var browser = new AzureBlobStorageBrowser(container);

        await browser.RenameAsync(
            Entry("old.txt"),
            "new.txt",
            progress: null,
            CancellationToken.None);

        Assert.NotNull(destination.CopyOptions);
        Assert.Equal(sourceETag, destination.CopyOptions.SourceConditions?.IfMatch);
        Assert.Equal(ETag.All, destination.CopyOptions.DestinationConditions?.IfNoneMatch);
        Assert.Collection(
            source.Deletes,
            delete => Assert.Equal(sourceETag, delete.Conditions?.IfMatch));
    }

    [Fact]
    public async Task Rename_reports_a_conflict_when_the_source_changes_after_copy()
    {
        var container = new TestContainer();
        var source = container.Blob("old.txt", new ETag("\"original\""));
        source.DeleteFailure = new RequestFailedException(412, "source changed");
        var destination = container.Blob("new.txt", new ETag("\"destination\""));
        destination.CopyOperation = new TestCopyOperation("copy-1");
        var browser = new AzureBlobStorageBrowser(container);

        var exception = await Assert.ThrowsAsync<StorageBuddyException>(() => browser.RenameAsync(
            Entry("old.txt"),
            "new.txt",
            progress: null,
            CancellationToken.None));

        Assert.Equal(StorageProblem.Conflict, exception.Problem);
        Assert.Empty(destination.Deletes);
        Assert.Equal(new ETag("\"original\""), source.Deletes.Single().Conditions?.IfMatch);
    }

    [Fact]
    public async Task Folder_rename_uses_each_source_etag_when_deleting_originals()
    {
        var container = new TestContainer();
        var firstETag = new ETag("\"first\"");
        var secondETag = new ETag("\"second\"");
        var first = container.Blob("old/first.txt", firstETag);
        var second = container.Blob("old/second.txt", secondETag);
        container.Blob("new/first.txt", new ETag("\"new-first\"")).CopyOperation =
            new TestCopyOperation("copy-first");
        container.Blob("new/second.txt", new ETag("\"new-second\"")).CopyOperation =
            new TestCopyOperation("copy-second");
        container.ListedNames["old/"] = ["old/first.txt", "old/second.txt"];
        var browser = new AzureBlobStorageBrowser(container);

        await browser.RenameAsync(
            Entry("old", isFolder: true),
            "new",
            progress: null,
            CancellationToken.None);

        Assert.Equal(firstETag, first.Deletes.Single().Conditions?.IfMatch);
        Assert.Equal(secondETag, second.Deletes.Single().Conditions?.IfMatch);
        Assert.All(
            container.Clients.Values.Where(client => client.Path.StartsWith("new/", StringComparison.Ordinal)),
            client => Assert.NotNull(client.CopyOptions));
    }

    [Fact]
    public async Task Delete_preserves_the_exact_blob_name()
    {
        var container = new TestContainer();
        var exact = container.Blob("Report/", new ETag("\"report\""));
        var browser = new AzureBlobStorageBrowser(container);

        await browser.DeleteAsync(
            Entry("Report/"),
            progress: null,
            CancellationToken.None);

        Assert.Single(exact.Deletes);
        Assert.DoesNotContain(container.Clients.Keys, path => path == "Report");
    }

    [Fact]
    public async Task Create_folder_uses_valid_marker_metadata()
    {
        var container = new TestContainer();
        var browser = new AzureBlobStorageBrowser(container);

        await browser.CreateFolderAsync(null, "Empty", CancellationToken.None);

        var marker = container.Clients["Empty/.storagebuddy-folder"];
        Assert.NotNull(marker.UploadOptions);
        Assert.Equal("true", marker.UploadOptions.Metadata["storagebuddy_folder"]);
        Assert.DoesNotContain(marker.UploadOptions.Metadata.Keys, key => key == "storagebuddy-folder");
    }

    [Fact]
    public async Task Canceled_copy_wait_aborts_and_conditionally_removes_the_destination()
    {
        var container = new TestContainer();
        container.Blob("old.txt", new ETag("\"source\""));
        var destination = container.Blob("new.txt", new ETag("\"destination\""), "copy-1");
        using var cancellation = new CancellationTokenSource();
        destination.CopyOperation = new TestCopyOperation(
            "copy-1",
            new OperationCanceledException("copy wait cancelled"),
            cancellation.Cancel);
        var browser = new AzureBlobStorageBrowser(container);

        await Assert.ThrowsAsync<OperationCanceledException>(() => browser.RenameAsync(
            Entry("old.txt"),
            "new.txt",
            progress: null,
            cancellation.Token));

        Assert.Single(destination.Aborts);
        Assert.Equal("copy-1", destination.Aborts[0].CopyId);
        Assert.False(destination.Aborts[0].CancellationToken.CanBeCanceled);
        var delete = Assert.Single(destination.Deletes);
        Assert.Equal(new ETag("\"destination\""), delete.Conditions?.IfMatch);
        Assert.False(delete.CancellationToken.CanBeCanceled);
        Assert.Empty(container.Clients["old.txt"].Deletes);
    }

    [Fact]
    public async Task Failed_copy_properties_cleanup_preserves_a_newer_destination()
    {
        var container = new TestContainer();
        container.Blob("old.txt", new ETag("\"source\""));
        var destination = container.Blob(
            "new.txt",
            new ETag("\"concurrent\""),
            copyId: "another-copy");
        destination.CopyOperation = new TestCopyOperation("copy-1");
        destination.PropertyFailures.Enqueue(new RequestFailedException(500, "properties failed"));
        var browser = new AzureBlobStorageBrowser(container);

        var exception = await Assert.ThrowsAsync<StorageBuddyException>(() => browser.RenameAsync(
            Entry("old.txt"),
            "new.txt",
            progress: null,
            CancellationToken.None));

        Assert.Equal(StorageProblem.Unavailable, exception.Problem);
        Assert.Empty(destination.Deletes);
        Assert.Empty(container.Clients["old.txt"].Deletes);
    }

    private static StorageEntry Entry(string path, bool isFolder = false) => new()
    {
        Name = BlobPath.Leaf(path),
        Path = path,
        IsFolder = isFolder
    };

    private sealed class TestContainer : BlobContainerClient
    {
        public TestContainer() : base()
        {
        }

        public Dictionary<string, TestBlobClient> Clients { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, IReadOnlyList<string>> ListedNames { get; } =
            new(StringComparer.Ordinal);

        public TestBlobClient Blob(
            string path,
            ETag eTag,
            string? copyId = null,
            CopyStatus? copyStatus = null) =>
            Clients.TryGetValue(path, out var existing)
                ? existing
                : Clients[path] = new TestBlobClient(path, eTag, copyId, copyStatus);

        public override BlobClient GetBlobClient(string blobName) =>
            Blob(blobName, new ETag("\"etag\""));

        public override AsyncPageable<BlobItem> GetBlobsAsync(
            BlobTraits traits = BlobTraits.None,
            BlobStates states = BlobStates.None,
            string? prefix = null,
            CancellationToken cancellationToken = default) =>
            new TestAsyncPageable(
                ListedNames.TryGetValue(prefix ?? "", out var names)
                    ? names.Select(name => BlobsModelFactory.BlobItem(name, false, null!, null, null))
                    : []);
    }

    private sealed class TestBlobClient : BlobClient
    {
        public TestBlobClient(
            string path,
            ETag eTag,
            string? copyId,
            CopyStatus? copyStatus) : base()
        {
            Path = path;
            ETag = eTag;
            CopyId = copyId;
            CopyStatus = copyStatus;
        }

        public string Path { get; }
        public ETag ETag { get; }
        public string? CopyId { get; }
        public CopyStatus? CopyStatus { get; }
        public CopyFromUriOperation CopyOperation { get; set; } =
            new TestCopyOperation("copy");
        public BlobCopyFromUriOptions? CopyOptions { get; private set; }
        public BlobUploadOptions? UploadOptions { get; private set; }
        public Queue<RequestFailedException> PropertyFailures { get; } = new();
        public List<DeleteCall> Deletes { get; } = [];
        public List<AbortCall> Aborts { get; } = [];
        public RequestFailedException? DeleteFailure { get; set; }

        public override Uri Uri { get; } = new("https://example.blob.core.windows.net/container/blob");

        public override Task<Response<bool>> ExistsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(false, null!));

        public override Task<Response<BlobProperties>> GetPropertiesAsync(
            BlobRequestConditions? conditions = null,
            CancellationToken cancellationToken = default)
        {
            if (PropertyFailures.TryDequeue(out var failure))
                return Task.FromException<Response<BlobProperties>>(failure);

            return Task.FromResult(Response.FromValue(
                Properties(ETag, CopyId, CopyStatus),
                null!));
        }

        public override Task<CopyFromUriOperation> StartCopyFromUriAsync(
            Uri source,
            BlobCopyFromUriOptions options,
            CancellationToken cancellationToken = default)
        {
            CopyOptions = options;
            return Task.FromResult(CopyOperation);
        }

        public override Task<Response> AbortCopyFromUriAsync(
            string copyId,
            BlobRequestConditions? conditions = null,
            CancellationToken cancellationToken = default)
        {
            Aborts.Add(new(copyId, conditions, cancellationToken));
            return Task.FromResult<Response>(null!);
        }

        public override Task<Response<bool>> DeleteIfExistsAsync(
            DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None,
            BlobRequestConditions? conditions = null,
            CancellationToken cancellationToken = default)
        {
            Deletes.Add(new(conditions, cancellationToken));
            if (DeleteFailure is not null)
                return Task.FromException<Response<bool>>(DeleteFailure);

            return Task.FromResult(Response.FromValue(true, null!));
        }

        public override Task<Response<BlobContentInfo>> UploadAsync(
            Stream content,
            BlobUploadOptions options,
            CancellationToken cancellationToken = default)
        {
            UploadOptions = options;
            return Task.FromResult(Response.FromValue<BlobContentInfo>(null!, null!));
        }
    }

    private sealed class TestCopyOperation(
        string id,
        Exception? waitFailure = null,
        Action? beforeWait = null) : CopyFromUriOperation
    {
        public override bool HasCompleted => waitFailure is null;
        public override bool HasValue => waitFailure is null;
        public override string Id => id;
        public override long Value => 0;
        public override Response GetRawResponse() => null!;
        public override Response UpdateStatus(CancellationToken cancellationToken = default) => null!;

        public override ValueTask<Response> UpdateStatusAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Response>(null!);

        public override ValueTask<Response<long>> WaitForCompletionAsync(
            CancellationToken cancellationToken = default) =>
            Wait();

        public override ValueTask<Response<long>> WaitForCompletionAsync(
            TimeSpan pollingInterval,
            CancellationToken cancellationToken = default) =>
            Wait();

        private ValueTask<Response<long>> Wait()
        {
            beforeWait?.Invoke();
            return waitFailure is null
                ? ValueTask.FromResult(Response.FromValue(0L, null!))
                : ValueTask.FromException<Response<long>>(waitFailure);
        }
    }

    private sealed class TestAsyncPageable(IEnumerable<BlobItem> items) : AsyncPageable<BlobItem>
    {
        public override async IAsyncEnumerable<Page<BlobItem>> AsPages(
            string? continuationToken = null,
            int? pageSizeHint = null)
        {
            await Task.Yield();
            yield return Page<BlobItem>.FromValues(items.ToList(), continuationToken: null, null!);
        }
    }

    private static BlobProperties Properties(
        ETag eTag,
        string? copyId,
        CopyStatus? copyStatus) =>
        BlobsModelFactory.BlobProperties(
            lastModified: DateTimeOffset.UtcNow,
            leaseDuration: default,
            leaseState: default,
            leaseStatus: default,
            contentLength: 0,
            destinationSnapshot: null,
            eTag: eTag,
            contentHash: null,
            contentEncoding: null,
            contentDisposition: null,
            contentLanguage: null,
            isIncrementalCopy: false,
            cacheControl: null,
            copyStatus: copyStatus ?? default,
            blobSequenceNumber: 0,
            copySource: null,
            acceptRanges: null,
            copyProgress: null,
            blobCommittedBlockCount: 0,
            copyId: copyId,
            isServerEncrypted: false,
            copyStatusDescription: null,
            encryptionKeySha256: null,
            copyCompletedOn: default,
            accessTier: null,
            blobType: BlobType.Block,
            accessTierInferred: false,
            metadata: new Dictionary<string, string>(),
            archiveStatus: null,
            createdOn: default,
            accessTierChangedOn: default,
            contentType: "application/octet-stream");

    private sealed record DeleteCall(
        BlobRequestConditions? Conditions,
        CancellationToken CancellationToken);

    private sealed record AbortCall(
        string CopyId,
        BlobRequestConditions? Conditions,
        CancellationToken CancellationToken);
}
