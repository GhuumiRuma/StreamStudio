using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Recording;

public sealed class RecordingStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-recording-storage-" + Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

    public RecordingStorageTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void Cleanup_is_off_by_default_and_preserves_existing_recordings()
    {
        var old = ManagedFile(_root, 1, bytes: 16);

        var result = Storage().Cleanup(_root, null, new StreamRecordingSettings(), _now);

        Assert.True(File.Exists(old));
        Assert.Equal(0, result.DeletedCount);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void Cleanup_only_removes_completed_app_managed_full_streams()
    {
        var active = ManagedFile(_root, 1, bytes: 16);
        var completed = ManagedFile(_root, 2, bytes: 16);
        var unmarked = ManagedFile(_root, 4, bytes: 16);
        File.Delete(unmarked + RecordingStorage.MarkerSuffix);
        var imported = Path.Combine(_root, "holiday.mp4");
        var edited = Path.Combine(_root, "Stream-2026-01-01-120000-" + new string('a', 32) + "-edited.mp4");
        var clips = Path.Combine(_root, "Clips");
        Directory.CreateDirectory(clips);
        var clip = ManagedFile(clips, 3, bytes: 16);
        File.WriteAllBytes(imported, [1]);
        File.WriteAllBytes(edited, [1]);
        SetOld(active);
        SetOld(completed);
        SetOld(unmarked);
        SetOld(imported);
        SetOld(edited);
        SetOld(clip);

        var result = Storage().Cleanup(_root, active, Enabled(ageDays: 1), _now);

        Assert.Equal(1, result.DeletedCount);
        Assert.False(File.Exists(completed));
        Assert.True(File.Exists(active));
        Assert.True(File.Exists(unmarked));
        Assert.True(File.Exists(imported));
        Assert.True(File.Exists(edited));
        Assert.True(File.Exists(clip));
    }

    [Fact]
    public void Age_and_storage_boundaries_do_not_delete_at_the_limit()
    {
        var file = ManagedFile(_root, 1, bytes: 1024L * 1024 * 1024);
        File.SetLastWriteTimeUtc(file, _now.UtcDateTime.AddDays(-30));

        var result = Storage().Cleanup(_root, null, Enabled(ageDays: 30, maxStorageGb: 1), _now);

        Assert.True(File.Exists(file));
        Assert.Equal(0, result.DeletedCount);
    }

    [Fact]
    public void Storage_limit_removes_oldest_completed_recording_only_after_limit_is_passed()
    {
        var oldest = ManagedFile(_root, 1, bytes: 1024L * 1024 * 1024);
        var newest = ManagedFile(_root, 2, bytes: 1);
        File.SetLastWriteTimeUtc(oldest, _now.UtcDateTime.AddHours(-2));
        File.SetLastWriteTimeUtc(newest, _now.UtcDateTime.AddHours(-1));

        var result = Storage().Cleanup(_root, null, Enabled(ageDays: 30, maxStorageGb: 1), _now);

        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(newest));
        Assert.Equal(1, result.DeletedCount);
    }

    [Fact]
    public void Cleanup_manages_completed_recordings_with_stream_titles()
    {
        var file = Path.Combine(_root, RecordingNames.StreamFileName(_now, "Raid night"));
        File.WriteAllBytes(file, [1]);
        File.WriteAllText(file + RecordingStorage.MarkerSuffix, "Stream Studio completed recording v1");
        SetOld(file);

        var result = Storage().Cleanup(_root, null, Enabled(ageDays: 1), _now);

        Assert.False(File.Exists(file));
        Assert.Equal(1, result.DeletedCount);
    }

    [Fact]
    public void Unsafe_candidate_paths_and_invalid_limits_never_delete()
    {
        var outside = Path.Combine(Path.GetDirectoryName(_root)!, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        var file = ManagedFile(outside, 1, bytes: 16);
        SetOld(file);
        try
        {
            var unsafeResult = Storage().Cleanup(_root, null, Enabled(ageDays: 1), _now, [Path.Combine(_root, "..", Path.GetFileName(outside), Path.GetFileName(file))]);
            var unsafeActiveResult = Storage().Cleanup(_root, Path.Combine(_root, "..", Path.GetFileName(outside), Path.GetFileName(file)), Enabled(ageDays: 1), _now);
            var invalid = Enabled(ageDays: 0);
            var invalidResult = Storage().Cleanup(outside, null, invalid, _now);

            Assert.True(File.Exists(file));
            Assert.Equal(0, unsafeResult.DeletedCount);
            Assert.Equal(0, unsafeActiveResult.DeletedCount);
            Assert.Contains("active recording path", unsafeActiveResult.Problem, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, invalidResult.DeletedCount);
            Assert.Contains("invalid", invalidResult.Problem, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(outside))
                Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void Reparse_point_in_a_recording_folder_ancestor_fails_closed()
    {
        var file = ManagedFile(_root, 1, bytes: 16);
        SetOld(file);
        var blockedAncestor = Directory.GetParent(_root)!.FullName;
        var storage = new RecordingStorage(
            NullLogger.Instance,
            path => string.Equals(Path.GetFullPath(path), blockedAncestor, StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : File.GetAttributes(path));

        var result = storage.Cleanup(_root, null, Enabled(ageDays: 1), _now);

        Assert.True(File.Exists(file));
        Assert.Equal(0, result.DeletedCount);
        Assert.Contains("parent folders", result.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Failure_after_deletion_reports_the_partial_result()
    {
        var old = ManagedFile(_root, 1, bytes: 16);
        var recent = ManagedFile(_root, 2, bytes: 16);
        SetOld(old);
        File.SetLastWriteTimeUtc(recent, _now.UtcDateTime);
        var storage = new RecordingStorage(
            NullLogger.Instance,
            afterAgeCleanup: () => throw new IOException("Injected failure after age cleanup."));

        var result = storage.Cleanup(_root, null, Enabled(ageDays: 30), _now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.Equal(1, result.DeletedCount);
        Assert.Equal(16, result.DeletedBytes);
        Assert.Contains("removed 1 recording", result.Problem, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Nothing was removed", result.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void File_errors_are_reported_and_the_recording_is_kept()
    {
        var file = ManagedFile(_root, 1, bytes: 16);
        SetOld(file);
        using var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = Storage().Cleanup(_root, null, Enabled(ageDays: 1), _now);

        Assert.True(File.Exists(file));
        Assert.NotNull(result.Problem);
        Assert.Equal(0, result.DeletedCount);
    }

    private RecordingStorage Storage() => new(NullLogger.Instance);

    private StreamRecordingSettings Enabled(int ageDays = 30, int maxStorageGb = 100) => new()
    {
        AutoCleanup = true,
        CleanupAgeDays = ageDays,
        MaxStorageGb = maxStorageGb,
    };

    private string ManagedFile(string folder, int number, long bytes)
    {
        var path = Path.Combine(folder, $"Stream-2026-01-01-12000{number}-{number:x32}.mp4");
        using var stream = File.Create(path);
        stream.SetLength(bytes);
        File.WriteAllText(path + RecordingStorage.MarkerSuffix, "Stream Studio completed recording v1");
        return path;
    }

    private void SetOld(string path) => File.SetLastWriteTimeUtc(path, _now.UtcDateTime.AddDays(-90));
}
