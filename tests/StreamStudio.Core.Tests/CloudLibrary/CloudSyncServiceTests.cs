using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudSyncServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-cloudsync-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly FakeApi _api = new();
    private readonly CloudSyncJournal _journal;

    public CloudSyncServiceTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _journal = new CloudSyncJournal(_paths, NullLogger<CloudSyncJournal>.Instance);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private CloudSyncService Service() => new(
        _paths,
        new CloudUploadEligibility(_paths),
        new CloudUploader(_api, new FakeTransport(), TimeProvider.System),
        new CloudDownloader(_api, new HttpClient()),
        _api,
        new NoMedia(),
        _journal,
        NullLogger<CloudSyncService>.Instance);

    private string Write(string folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Wav() => [.. "RIFF"u8, 0x24, 0, 0, 0, .. "WAVE"u8, .. "fmt "u8, 1, 2, 3, 4];

    [Fact]
    public async Task A_good_file_is_sent_once_and_not_looked_at_again()
    {
        var path = Write(_paths.MediaDir, "a.wav", Wav());
        var service = Service();

        await service.SendAsync(CancellationToken.None);
        Assert.Equal(1, service.Status.Sent);
        await service.SendAsync(CancellationToken.None);

        Assert.Equal(1, _api.Starts);
        Assert.Equal(CloudSyncState.Sent, _journal.Find(path)!.State);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task A_file_the_library_refuses_stays_on_this_PC_and_is_not_retried_until_it_changes()
    {
        var path = Write(_paths.MediaDir, "a.wav", Wav());
        _api.Refuse = new CloudLibraryException(CloudProblemKind.OverLimit, "The library is full.");
        var service = Service();

        await service.SendAsync(CancellationToken.None);
        _api.Refuse = null;
        await service.SendAsync(CancellationToken.None);

        var entry = _journal.Find(path)!;
        Assert.Equal(CloudSyncState.KeptHere, entry.State);
        Assert.Equal("The library is full.", entry.Reason);
        Assert.Equal(1, _api.Starts);
        Assert.True(File.Exists(path));

        File.AppendAllText(path, "more");
        await service.SendAsync(CancellationToken.None);
        Assert.Equal(CloudSyncState.Sent, _journal.Find(path)!.State);
    }

    [Fact]
    public async Task A_retry_looks_at_a_kept_file_again()
    {
        var path = Write(_paths.MediaDir, "a.wav", Wav());
        _api.Refuse = new CloudLibraryException(CloudProblemKind.Invalid, "Not accepted.");
        var service = Service();
        await service.SendAsync(CancellationToken.None);

        _api.Refuse = null;
        service.Retry(path);
        await service.SendAsync(CancellationToken.None);

        Assert.Equal(CloudSyncState.Sent, _journal.Find(path)!.State);
    }

    [Fact]
    public async Task A_file_of_an_unsupported_kind_is_kept_here_without_asking_the_library()
    {
        var path = Write(_paths.MediaDir, "a.png", "not really a picture"u8.ToArray());

        await Service().SendAsync(CancellationToken.None);

        Assert.Equal(CloudSyncState.KeptHere, _journal.Find(path)!.State);
        Assert.Equal(0, _api.Starts);
    }

    [Fact]
    public async Task A_recording_still_being_written_is_left_alone_and_not_remembered()
    {
        var path = Write(_paths.StreamRecordingsDir, "live.mp4", [0, 0, 0, 0x18, .. "ftypmp42"u8, 0, 0, 0, 0]);
        using var open = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        await Service().SendAsync(CancellationToken.None);

        Assert.Null(_journal.Find(path));
        Assert.Equal(0, _api.Starts);
    }

    [Fact]
    public async Task Signing_in_problems_stop_the_run_with_a_plain_message_and_keep_nothing()
    {
        var first = Write(_paths.MediaDir, "a.wav", Wav());
        Write(_paths.MediaDir, "b.wav", Wav().Append((byte)9).ToArray());
        _api.Refuse = new CloudLibraryException(CloudProblemKind.SignInRequired, "Sign in to continue.");
        var service = Service();

        await service.SendAsync(CancellationToken.None);

        Assert.Equal("Sign in to continue.", service.Status.Message);
        Assert.Equal(1, _api.Starts);
        Assert.Null(_journal.Find(first));
    }

    [Fact]
    public async Task The_journal_survives_a_restart()
    {
        var path = Write(_paths.MediaDir, "a.wav", Wav());
        await Service().SendAsync(CancellationToken.None);

        var reopened = new CloudSyncJournal(_paths, NullLogger<CloudSyncJournal>.Instance);

        Assert.Equal(CloudSyncState.Sent, reopened.Find(path)!.State);
    }

    [Theory]
    [InlineData("Stream 2026.mp4", "Stream 2026")]
    [InlineData("..\\..\\evil.mp4", "evil")]
    [InlineData("a:b*c?.mp4", "bc")]
    [InlineData("...", "Recording")]
    public void Restored_names_are_made_safe(string name, string expected) => Assert.Equal(expected, CloudSyncService.SafeStem(name));

    [Fact]
    public void WebM_stickers_are_recognised_as_artwork()
    {
        var found = CloudUploadEligibility.Sniff([0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Equal((CloudAssetKind.Video, "video/webm"), found);
        Assert.True(CloudLibraryRules.RoleMatchesKind(CloudAssetRole.Artwork, CloudAssetKind.Video));
    }

    private sealed class FakeApi : ICloudLibraryApi
    {
        public int Starts { get; private set; }

        public CloudLibraryException? Refuse { get; set; }

        public Task<CloudLibraryListing> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new CloudLibraryListing { Assets = [], UsedBytes = 0, LimitBytes = CloudLibraryRules.LimitBytes });

        public Task<StartUploadResponse> StartUploadAsync(StartUploadRequest request, CancellationToken cancellationToken)
        {
            Starts++;
            if (Refuse is not null) throw Refuse;
            return Task.FromResult(new StartUploadResponse
            {
                Asset = Asset(request),
                Grant = new TransferGrant
                {
                    AssetId = new string('a', 32),
                    AssetVersion = 1,
                    Url = "https://account.blob.core.windows.net/library/assets/x/v1?sig=x",
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
                }
            });
        }

        public Task<TransferGrant> RefreshUploadGrantAsync(string assetId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CloudAsset> CompleteUploadAsync(string assetId, CancellationToken cancellationToken) =>
            Task.FromResult(Asset(new StartUploadRequest { Kind = CloudAssetKind.Audio, Role = CloudAssetRole.Sound, Name = "a", MimeType = "audio/wav", Bytes = 1, Sha256 = new string('b', 64) }));

        public Task<TransferGrant> DownloadGrantAsync(string assetId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(string assetId, CancellationToken cancellationToken) => throw new NotSupportedException();

        private static CloudAsset Asset(StartUploadRequest r) => new()
        {
            AssetId = new string('a', 32),
            AssetVersion = 1,
            Kind = r.Kind,
            Role = r.Role,
            Name = r.Name,
            MimeType = r.MimeType,
            Bytes = r.Bytes,
            Sha256 = r.Sha256,
            State = CloudAssetState.Committed,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    private sealed class FakeTransport : IBlockTransport
    {
        public Task<IReadOnlyDictionary<string, long>> StagedAsync(Uri address, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

        public Task StageAsync(Uri address, string blockId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CommitAsync(Uri address, IReadOnlyList<string> blockIds, string mimeType, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoMedia : IMediaLibrary
    {
        public Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(MediaImportResult.Fail("no"));

        public Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(MediaImportResult.Fail("no"));

        public string? GetPath(string? mediaId) => null;

        public void Delete(string? mediaId)
        {
        }
    }
}
