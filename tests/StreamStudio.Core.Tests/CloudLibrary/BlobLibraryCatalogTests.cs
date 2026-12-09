using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using System.Text.Json;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class BlobLibraryCatalogTests
{
    private static readonly DateTimeOffset Added = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static BlobItem Blob(string name, string? mime = null, long bytes = 100) =>
        BlobsModelFactory.BlobItem(name: BlobLibraryCatalog.ReelForgePrefix + name,
            properties: BlobsModelFactory.BlobItemProperties(accessTierInferred: false,
                contentLength: bytes, contentType: mime, createdOn: Added));

    [Fact]
    public async Task Every_page_and_nested_folder_is_listed_even_without_a_StreamStudio_catalog()
    {
        var container = new Container(
            [Blob("2026-12-08/20261208120000-abc123-Clip.mp4", "video/mp4")],
            [Blob("2026-12-08/nested/project.rf"), Blob("empty.txt", bytes: 0), Blob("folder/")]);
        var catalog = new BlobLibraryCatalog(container);

        var assets = await catalog.ReadAsync(CancellationToken.None);

        Assert.Equal(["Clip.mp4", "project.rf", "empty.txt"], assets.Select(a => a.Name));
        Assert.Equal(CloudAssetRole.Reel, assets[0].Role);
        Assert.Equal(CloudAssetKind.File, assets[1].Kind);
        Assert.Equal(CloudAssetRole.File, assets[1].Role);
        Assert.Equal(0, assets[2].Bytes);
        Assert.All(assets, asset =>
        {
            Assert.True(asset.ReadOnly);
            Assert.True(CloudLibraryRules.IsAssetId(asset.AssetId));
            Assert.Equal(Added, asset.CreatedAt);
            Assert.Equal(CloudAssetState.Committed, asset.State);
        });
        Assert.Null(container.Catalog.Saved);
    }

    [Fact]
    public async Task Names_can_repeat_but_ids_are_distinct_stable_and_new_files_appear_on_refresh()
    {
        var container = new Container([Blob("day-one/clip.mp4"), Blob("day-two/clip.mp4")]);
        var catalog = new BlobLibraryCatalog(container);
        var first = await catalog.ReadAsync(CancellationToken.None);
        container.Pages.Add([Blob("new/sound.wav", "audio/wav")]);

        var refreshed = await catalog.ReadAsync(CancellationToken.None);

        Assert.Equal(2, first.Select(a => a.AssetId).Distinct().Count());
        Assert.Equal(first, refreshed.Take(2));
        Assert.Equal(CloudAssetRole.Sound, refreshed[2].Role);
    }

    [Fact]
    public async Task Updates_count_ReelForge_bytes_but_only_save_StreamStudio_entries()
    {
        var container = new Container([Blob("picture.webp", "image/webp", bytes: 1234)]);
        var catalog = new BlobLibraryCatalog(container);
        var service = new LibraryService(catalog, new LibraryServiceTests.MemoryStore(), TimeProvider.System);
        var upload = await service.StartAsync(new StartUploadRequest
        {
            Kind = CloudAssetKind.Video, Role = CloudAssetRole.Recording, Name = "Stream.mp4",
            MimeType = "video/mp4", Bytes = 100, Sha256 = new string('a', 64)
        }, CancellationToken.None);

        var saved = JsonSerializer.Deserialize<List<CloudAsset>>(container.Catalog.Saved!, CloudLibraryJson.Options)!;
        Assert.Equal(upload.Asset, Assert.Single(saved));
        Assert.False(saved[0].ReadOnly);
        var listing = await service.ListAsync(CancellationToken.None);
        Assert.Equal(2, listing.Assets.Count);
        Assert.Equal(1334, listing.UsedBytes);
    }

    [Fact]
    public async Task ReelForge_files_can_be_downloaded_from_their_original_path_but_never_changed()
    {
        var container = new Container([Blob("same.mp4", "video/mp4")],
            [Blob("nested/20261208120000-abc123-clip.mp4", "video/mp4")]);
        var store = new LibraryServiceTests.MemoryStore();
        var service = new LibraryService(new BlobLibraryCatalog(container), store, TimeProvider.System);
        var asset = (await service.ListAsync(CancellationToken.None)).Assets[1];

        var download = await service.DownloadAsync(asset.AssetId, CancellationToken.None);
        var delete = await Assert.ThrowsAsync<LibraryException>(() => service.DeleteAsync(asset.AssetId, CancellationToken.None));
        var regrant = await Assert.ThrowsAsync<LibraryException>(() => service.RegrantAsync(asset.AssetId, CancellationToken.None));
        var complete = await Assert.ThrowsAsync<LibraryException>(() => service.CompleteAsync(asset.AssetId, CancellationToken.None));

        Assert.Equal($"read:{BlobLibraryCatalog.ReelForgePrefix}nested/20261208120000-abc123-clip.mp4", download.Url);
        Assert.Equal(asset.AssetId, download.AssetId);
        Assert.Equal(CloudProblemKind.Invalid, delete.Kind);
        Assert.Equal(CloudProblemKind.Invalid, regrant.Kind);
        Assert.Equal(CloudProblemKind.Invalid, complete.Kind);
        Assert.Empty(store.Lengths);
        Assert.Empty(store.Sealed);
        Assert.Null(container.Catalog.Saved);
    }

    [Fact]
    public async Task External_download_resolution_never_accepts_a_missing_id_or_a_blob_path()
    {
        var container = new Container([Blob("clip.mp4", "video/mp4"), Blob("folder/")]);
        var catalog = new BlobLibraryCatalog(container);
        var first = Assert.Single(await catalog.ReadAsync(CancellationToken.None));
        container.Pages.Clear();
        await Assert.ThrowsAsync<LibraryException>(() => catalog.ReadOnlyBlobNameAsync(first.AssetId, CancellationToken.None));
        await Assert.ThrowsAsync<LibraryException>(() => catalog.ReadOnlyBlobNameAsync("reelforge/uploads/clip.mp4", CancellationToken.None));
    }

    [Fact]
    public async Task ReelForge_usage_cannot_be_spent_again_on_new_uploads()
    {
        var container = new Container([Blob("large.mov", "video/quicktime", CloudLibraryRules.LimitBytes)]);
        var service = new LibraryService(new BlobLibraryCatalog(container),
            new LibraryServiceTests.MemoryStore(), TimeProvider.System);

        var problem = await Assert.ThrowsAsync<LibraryException>(() => service.StartAsync(new StartUploadRequest
        {
            Kind = CloudAssetKind.Video, Role = CloudAssetRole.Recording, Name = "Stream.mp4",
            MimeType = "video/mp4", Bytes = 1, Sha256 = new string('a', 64)
        }, CancellationToken.None));

        Assert.Equal(CloudProblemKind.OverLimit, problem.Kind);
        Assert.Null(container.Catalog.Saved);
    }

    [Fact]
    public async Task Listing_failures_are_reported_instead_of_showing_an_incomplete_library()
    {
        var container = new Container { Failure = new RequestFailedException(403, "Denied") };

        await Assert.ThrowsAsync<RequestFailedException>(() => new BlobLibraryCatalog(container).ReadAsync(CancellationToken.None));
    }

    private sealed class Container(params BlobItem[][] pages) : BlobContainerClient
    {
        public List<BlobItem[]> Pages { get; } = [.. pages];
        public CatalogBlob Catalog { get; } = new();
        public RequestFailedException? Failure { get; init; }

        public override BlobClient GetBlobClient(string blobName)
        {
            Assert.Equal(BlobLibraryCatalog.BlobName, blobName);
            return Catalog;
        }

        public override AsyncPageable<BlobItem> GetBlobsAsync(BlobTraits traits = BlobTraits.None,
            BlobStates states = BlobStates.None, string? prefix = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal(BlobLibraryCatalog.ReelForgePrefix, prefix);
            Assert.Equal(BlobStates.None, states);
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return AsyncPageable<BlobItem>.FromPages(Pages.Select((items, i) =>
                Page<BlobItem>.FromValues(items, i < Pages.Count - 1 ? $"page-{i + 1}" : null, null!)));
        }
    }

    private sealed class CatalogBlob : BlobClient
    {
        public BinaryData? Saved { get; private set; }

        public override Task<Response<BlobDownloadResult>> DownloadContentAsync(CancellationToken cancellationToken)
        {
            if (Saved is null) throw new RequestFailedException(404, "Missing catalog");
            return Task.FromResult(Response.FromValue(BlobsModelFactory.BlobDownloadResult(Saved,
                BlobsModelFactory.BlobDownloadDetails(eTag: new ETag("catalog-version"))), null!));
        }

        public override Task<Response<BlobContentInfo>> UploadAsync(BinaryData content, BlobUploadOptions options,
            CancellationToken cancellationToken = default)
        {
            Assert.NotNull(options.Conditions);
            if (Saved is null) Assert.Equal(ETag.All, options.Conditions.IfNoneMatch);
            else Assert.Equal(new ETag("catalog-version"), options.Conditions.IfMatch);
            Saved = content;
            return Task.FromResult(Response.FromValue(BlobsModelFactory.BlobContentInfo(
                new ETag("catalog-version"), Added, null, null, null, 0), null!));
        }
    }
}
