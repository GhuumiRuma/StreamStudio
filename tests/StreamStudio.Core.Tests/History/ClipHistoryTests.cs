using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.History;
using StreamStudio.Core.Undo;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Settings;

namespace StreamStudio.Core.Tests.History;

/// <summary>Deleting a saved clip is one undoable change that keeps the very same file, plus the confirm words and the key-secrecy boundary.</summary>
public sealed class ClipHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-clip-history-" + Guid.NewGuid().ToString("N"));
    private readonly UndoHistory _history;
    private readonly ClipChanges _clips;

    public ClipHistoryTests()
    {
        Directory.CreateDirectory(_root);
        _history = new UndoHistory(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);
        _clips = new ClipChanges(_history, NullLogger<ClipChanges>.Instance);
    }

    public void Dispose()
    {
        _history.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    private string MakeClip(string name = "clip-1.mp4")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "frames");
        return path;
    }

    [Fact]
    public void The_clips_trash_is_hidden_and_what_an_earlier_run_left_in_it_is_emptied_at_start()
    {
        Assert.True(_clips.Delete(MakeClip()));
        var trash = Path.Combine(_root, ClipChanges.TrashFolderName);
        Assert.True(new DirectoryInfo(trash).Attributes.HasFlag(FileAttributes.Hidden));
        Assert.Single(Directory.GetFiles(trash));

        _ = new ClipChanges(_history, NullLogger<ClipChanges>.Instance, _root);

        Assert.False(Directory.Exists(trash));
    }

    [Fact]
    public void The_registered_clips_service_empties_the_folder_the_clips_are_really_trashed_into()
    {
        var paths = StreamStudio.Core.Storage.AppPaths.ForRoot(Path.Combine(_root, "app"));
        var trash = Path.Combine(paths.StreamClipsDir, ClipChanges.TrashFolderName);
        Directory.CreateDirectory(trash);
        File.WriteAllText(Path.Combine(trash, "old.mp4"), "left over");
        using var provider = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddLogging()
            .AddSingleton(paths)
            .AddStreamStudioUndo()
            .BuildServiceProvider();

        _ = provider.GetRequiredService<ClipChanges>();

        Assert.False(File.Exists(Path.Combine(trash, "old.mp4")));
    }

    [Fact]
    public void Undo_is_only_offered_for_a_clip_the_history_can_bring_back()
    {
        var path = MakeClip();
        var goneInExplorer = MakeClip("clip-2.mp4");
        File.Delete(goneInExplorer);
        Assert.False(_clips.CanBringBack(path));

        Assert.True(_clips.Delete(path));
        Assert.True(_clips.CanBringBack(path));
        Assert.False(_clips.CanBringBack(goneInExplorer));

        _history.Clear();
        Assert.False(_clips.CanBringBack(path));
    }

    [Fact]
    public async Task A_deleted_clip_comes_back_as_the_same_file_and_redo_deletes_it_again()
    {
        var path = MakeClip();
        Assert.True(_clips.Delete(path));
        Assert.False(File.Exists(path));

        Assert.True((await _history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.Equal("frames", File.ReadAllText(path));

        Assert.True((await _history.RedoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Delete_undo_delete_again_still_lets_the_second_undo_bring_the_clip_back()
    {
        var path = MakeClip();
        _clips.Delete(path);
        await _history.UndoAsync(TestContext.Current.CancellationToken);
        _clips.Delete(path);

        Assert.True((await _history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.Equal("frames", File.ReadAllText(path));
    }

    [Fact]
    public async Task A_name_taken_in_the_meantime_is_a_refusal_that_keeps_the_clip_in_the_trash()
    {
        var path = MakeClip();
        _clips.Delete(path);
        File.WriteAllText(path, "other");

        var result = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Done);
        Assert.Equal("other", File.ReadAllText(path));
        File.Delete(path);
        Assert.True((await _history.UndoAsync(TestContext.Current.CancellationToken)).Done);
        Assert.Equal("frames", File.ReadAllText(path));
    }

    [Fact]
    public void A_missing_clip_is_not_recorded()
    {
        Assert.False(_clips.Delete(Path.Combine(_root, "nothing.mp4")));
        Assert.Empty(_history.UndoItems);
    }

    [Fact]
    public void The_confirm_words_are_plain_and_say_nothing_about_obs_for_the_built_in_engine()
    {
        foreach (var view in new[] { GoLivePresenter.ConfirmGoLive(true), GoLivePresenter.ConfirmStop(true), GoLivePresenter.ConfirmNewKey(true) })
        {
            var text = view.Title + " " + view.Message + " " + view.ConfirmText;
            Assert.DoesNotContain("OBS", text);
            foreach (var jargon in new[] { "error", "http", "oauth", "token", "scope", "401" })
                Assert.DoesNotContain(jargon, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Diagnostics_and_crash_reports_have_no_way_to_reach_the_undo_history()
    {
        var types = new[] { typeof(DiagnosticsBuilder), typeof(CrashReportWriter) };
        foreach (var type in types)
        {
            var members = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Select(f => f.FieldType))
                .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).SelectMany(m => m.GetParameters().Select(p => p.ParameterType)));
            Assert.DoesNotContain(members, t => typeof(IUndoHistory).IsAssignableFrom(t) || typeof(HistoryEntry).IsAssignableFrom(t));
        }
    }
}
