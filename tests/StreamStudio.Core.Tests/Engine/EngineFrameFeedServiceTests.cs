using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>
/// The camera window's picture: its memory and event handed to each engine once, the engine told what to draw when
/// that changes, and told to stop when the window closes.
/// </summary>
public sealed partial class EngineFrameFeedServiceTests : IDisposable
{
    private readonly MemoryMappedFile _memory = MemoryMappedFile.CreateNew(null, 4096);
    private readonly EventWaitHandle _signal = new(false, EventResetMode.AutoReset);

    private FrameFeedBufferInfo Buffer =>
        new(_memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), 4096, 640, 360, _signal.SafeWaitHandle.DangerousGetHandle());

    public void Dispose()
    {
        _memory.Dispose();
        _signal.Dispose();
    }

    [Fact]
    public async Task Shares_the_memory_once_with_what_to_show_and_how_big()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetMaxSize(1280, 720);
        feed.SetBuffer(Buffer);
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the engine draws the camera");
        await feed.Settled;

        Assert.Equal(1, engine.FrameFeedStarts);
        Assert.Equal(0, engine.FrameFeedChanges);
        var start = engine.LastHandled(EngineProtocol.StartFrameFeed)!.Value;
        Assert.False(start.GetProperty("program").GetBoolean());
        Assert.Equal("Cam", start.GetProperty("sourceName").GetString());
        Assert.Equal(1280, start.GetProperty("maxWidth").GetInt32());
        Assert.Equal(720, start.GetProperty("maxHeight").GetInt32());
        Assert.Equal(640, start.GetProperty("width").GetInt32());
        Assert.Equal(360, start.GetProperty("height").GetInt32());
        Assert.Equal(4096, start.GetProperty("length").GetInt64());
    }

    [Fact]
    public async Task Keeps_its_own_handles_so_the_window_can_let_go_of_its_own()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        using var feed = NewFeed(harness);
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        var windowMemory = memory.SafeMemoryMappedFileHandle.DangerousGetHandle();
        var windowSignal = signal.SafeWaitHandle.DangerousGetHandle();

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(new FrameFeedBufferInfo(windowMemory, 4096, 640, 360, windowSignal));
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the engine got the memory");

        // The fake engine "receives" the handle values it was given, which are the service's own copies.
        var start = harness.Launcher.Latest!.LastHandled(EngineProtocol.StartFrameFeed)!.Value;
        var givenMemory = new IntPtr(start.GetProperty("handle").GetInt64());
        var givenSignal = new IntPtr(start.GetProperty("signal").GetInt64());
        Assert.NotEqual(windowMemory, givenMemory);
        Assert.NotEqual(windowSignal, givenSignal);
        Assert.True(CompareObjectHandles(windowMemory, givenMemory), "it should be the same memory");
        Assert.True(CompareObjectHandles(windowSignal, givenSignal), "it should be the same event");

        memory.Dispose();
        signal.Dispose();
        Assert.True(GetHandleInformation(givenMemory, out _), "the service's memory should outlive the window's handle");
        Assert.True(GetHandleInformation(givenSignal, out _), "the service's event should outlive the window's handle");
    }

    [Fact]
    public async Task A_window_opened_before_the_engine_starts_gets_its_picture_once_it_does()
    {
        await using var harness = new EngineTestHarness();
        using var feed = NewFeed(harness);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await feed.Settled;
        Assert.Equal(FrameFeedStatus.Off, feed.Status);

        await harness.StartRunningAsync();
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the engine started");

        var engine = harness.Launcher.Latest!;
        Assert.Equal(1, engine.FrameFeedStarts);
        Assert.False(engine.LastHandled(EngineProtocol.StartFrameFeed)!.Value.TryGetProperty("maxWidth", out _));
    }

    [Fact]
    public async Task Tells_the_engine_when_what_it_shows_or_its_size_changes()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));

        feed.SetChoice(FrameFeedChoice.Picture);
        await harness.WaitUntilAsync(() => engine.FrameFeedChanges == 1, "it was told to show everything");
        var change = engine.LastHandled(EngineProtocol.SetFrameFeed)!.Value;
        Assert.True(change.GetProperty("program").GetBoolean());
        Assert.False(change.TryGetProperty("sourceName", out _));
        Assert.Equal(1280, change.GetProperty("maxWidth").GetInt32());

        feed.SetMaxSize(1920, 1080);
        await harness.WaitUntilAsync(() => engine.FrameFeedChanges == 2, "it was told the window grew");
        change = engine.LastHandled(EngineProtocol.SetFrameFeed)!.Value;
        Assert.True(change.GetProperty("program").GetBoolean());
        Assert.Equal(1920, change.GetProperty("maxWidth").GetInt32());
        Assert.Equal(1080, change.GetProperty("maxHeight").GetInt32());

        feed.SetChoice(FrameFeedChoice.Source("Capture card"));
        await harness.WaitUntilAsync(() => engine.FrameFeedChanges == 3, "it was told to show the capture card");
        change = engine.LastHandled(EngineProtocol.SetFrameFeed)!.Value;
        Assert.False(change.GetProperty("program").GetBoolean());
        Assert.Equal("Capture card", change.GetProperty("sourceName").GetString());

        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "it still draws");
        Assert.Equal(1, engine.FrameFeedStarts);
    }

    [Fact]
    public async Task Sends_nothing_when_nothing_it_draws_changes()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));

        // A window that's briefly tiny keeps its last size.
        feed.SetMaxSize(1, 720);
        feed.SetMaxSize(1280, 1);
        feed.SetMaxSize(0, 0);
        feed.SetMaxSize(-1280, -720);
        feed.SetMaxSize(1280, 720);
        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetChoice(new FrameFeedChoice("Cam", false));
        feed.SetBuffer(Buffer);
        await feed.Settled;

        Assert.Equal(0, engine.FrameFeedChanges);
        Assert.Equal(1, engine.FrameFeedStarts);
        Assert.Equal(FrameFeedStatus.Running, feed.Status);
    }

    [Fact]
    public async Task Says_when_her_camera_is_missing_and_looks_again_when_asked()
    {
        var found = 0;
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { FindsFrameFeedSource = _ => Volatile.Read(ref found) == 1 };
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.SourceMissing, "the engine hasn't got the camera");

        // The same camera again: it may be back (added again), so the engine is asked once more.
        Volatile.Write(ref found, 1);
        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the camera is back");
        Assert.Equal(1, engine.FrameFeedChanges);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        await feed.Settled;
        Assert.Equal(1, engine.FrameFeedChanges);
        Assert.Equal(1, engine.FrameFeedStarts);
    }

    [Fact]
    public async Task Everything_viewers_see_is_always_there_to_show()
    {
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { FindsFrameFeedSource = _ => false };
        await harness.StartRunningAsync();
        using var feed = NewFeed(harness);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.SourceMissing, "the engine hasn't got the camera");

        feed.SetChoice(FrameFeedChoice.Picture);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "it shows everything instead");
    }

    [Fact]
    public async Task Closing_the_window_stops_the_drawing_and_popping_it_out_again_starts_it_again()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));

        feed.SetBuffer(null);
        await harness.WaitUntilAsync(() => engine.FrameFeedStops == 1 && feed.Status == FrameFeedStatus.Off, "the engine stopped drawing");
        feed.SetBuffer(null);
        await feed.Settled;
        Assert.Equal(1, engine.FrameFeedStops);

        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => engine.FrameFeedStarts == 2 && feed.Status == FrameFeedStatus.Running, "the engine draws again");
    }

    [Fact]
    public async Task Gives_the_memory_to_the_engine_that_replaces_one_that_stopped()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var first = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Picture);

        first.Crash();
        var second = await harness.WaitForRunningEngineAsync(2);

        await harness.WaitUntilAsync(() => second.FrameFeedStarts == 1 && feed.Status == FrameFeedStatus.Running, "the new engine draws");
        var start = second.LastHandled(EngineProtocol.StartFrameFeed)!.Value;
        Assert.True(start.GetProperty("program").GetBoolean());
        Assert.Equal(1280, start.GetProperty("maxWidth").GetInt32());
    }

    [Fact]
    public async Task When_the_engine_refuses_the_memory_it_says_so_and_waits_for_new_memory()
    {
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { StartFrameFeedFailure = "The camera window's memory is too small." };
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Failed, "the engine refused");

        // The same engine isn't asked again for the same memory.
        feed.SetChoice(FrameFeedChoice.Picture);
        feed.SetMaxSize(1920, 1080);
        await feed.Settled;
        Assert.Equal(1, Starts(engine));
        Assert.Equal(0, engine.FrameFeedChanges);
        Assert.Equal(FrameFeedStatus.Failed, feed.Status);

        // Popping the window out again brings new memory, which gets another try.
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        feed.SetBuffer(new FrameFeedBufferInfo(memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), 4096, 640, 360, _signal.SafeWaitHandle.DangerousGetHandle()));
        await harness.WaitUntilAsync(() => Starts(engine) == 2, "it tried the new memory");
        await feed.Settled;
        Assert.Equal(FrameFeedStatus.Failed, feed.Status);
        Assert.Equal(0, engine.FrameFeedStarts);
    }

    [Fact]
    public async Task Memory_it_cant_keep_leaves_the_window_black_and_good_memory_afterwards_works()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);
        feed.SetChoice(FrameFeedChoice.Source("Cam"));

        feed.SetBuffer(new FrameFeedBufferInfo(new IntPtr(0x7FFF_FFF0), 4096, 640, 360, new IntPtr(0x7FFF_FFF4)));
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Failed, "it couldn't keep the memory");
        await feed.Settled;
        Assert.Equal(0, Starts(engine));

        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the good memory works");
        Assert.Equal(1, engine.FrameFeedStarts);
    }

    [Fact]
    public async Task When_only_the_memory_reaches_the_engine_its_copy_there_is_closed_and_new_memory_gets_another_try()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);
        engine.CopyingHandle = copy =>
        {
            if (copy == 2)
            {
                throw new Win32Exception(5);
            }
        };

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Failed, "it couldn't hand over the event");
        await feed.Settled;

        // The engine was never told about the memory's copy, so it's closed there again.
        var closed = Assert.Single(engine.ClosedHandles);
        Assert.True(CompareObjectHandles(_memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), new IntPtr(closed)), "it should be the memory's copy");
        Assert.Equal(0, Starts(engine));

        // The same memory isn't tried again; popping the window out again is.
        feed.SetMaxSize(1920, 1080);
        await feed.Settled;
        Assert.Equal(0, Starts(engine));
        engine.CopyingHandle = null;
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        feed.SetBuffer(BufferIn(memory));
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the new memory works");
        Assert.Equal(1, engine.FrameFeedStarts);
        Assert.Single(engine.ClosedHandles);
    }

    [Fact]
    public async Task Closing_the_window_while_its_handles_are_handed_over_still_hands_over_both_and_then_stops()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = NewFeed(harness);
        engine.CopyingHandle = copy =>
        {
            if (copy == 1)
            {
                feed.SetBuffer(null);
            }
        };

        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => engine.FrameFeedStops == 1 && feed.Status == FrameFeedStatus.Off, "the engine was told the window closed");
        await feed.Settled;

        // Both reached the engine, which lets go of them when it stops, so nothing was left behind there.
        Assert.Equal(1, engine.FrameFeedStarts);
        Assert.Empty(engine.ClosedHandles);
    }

    [Fact]
    public async Task When_her_camera_is_deleted_it_says_so_and_when_Undo_brings_it_back_it_shows_it_again()
    {
        var found = 1;
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { FindsFrameFeedSource = _ => Volatile.Read(ref found) == 1 };
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));

        // Deleted, with other cameras left so the window stays on it: the engine stops drawing it and says so.
        Volatile.Write(ref found, 0);
        Says(engine, FeedId(engine), found: false);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.SourceMissing, "the page says her camera is gone");

        // Her camera list changed, so the window passes on the same choice: the engine is asked again.
        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        await feed.Settled;
        Assert.Equal(FrameFeedStatus.SourceMissing, feed.Status);

        // Undo adds it back under the same name: the engine draws it again and says so.
        Volatile.Write(ref found, 1);
        Says(engine, FeedId(engine), found: true);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "it shows her camera again");
        Assert.Equal(1, engine.FrameFeedStarts);
    }

    [Fact]
    public async Task When_the_engine_cant_draw_the_window_any_more_it_says_so_until_the_window_opens_again()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));

        Says(engine, FeedId(engine), found: true, failed: true);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Failed, "the page says to pop it out again");

        // That picture stays black, so the engine isn't asked to change it.
        feed.SetChoice(FrameFeedChoice.Picture);
        feed.SetMaxSize(1920, 1080);
        await feed.Settled;
        Assert.Equal(0, engine.FrameFeedChanges);
        Assert.Equal(FrameFeedStatus.Failed, feed.Status);

        // Popping the window out again starts a new picture.
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        feed.SetBuffer(BufferIn(memory));
        await harness.WaitUntilAsync(() => engine.FrameFeedStarts == 2 && feed.Status == FrameFeedStatus.Running, "it draws again");
        Assert.True(engine.LastHandled(EngineProtocol.StartFrameFeed)!.Value.GetProperty("program").GetBoolean());
    }

    [Fact]
    public async Task News_about_the_picture_from_before_the_window_opened_again_is_ignored()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));
        var before = FeedId(engine);
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        feed.SetBuffer(BufferIn(memory));
        await harness.WaitUntilAsync(() => engine.FrameFeedStarts == 2 && feed.Status == FrameFeedStatus.Running, "it draws into the new memory");
        await feed.Settled;
        var now = FeedId(engine);
        Assert.NotEqual(before, now);

        // The old picture's failure is passed over, so news about the new one after it still gets the engine asked again.
        Says(engine, before, found: true, failed: true);
        Says(engine, now, found: true);
        await harness.WaitUntilAsync(() => engine.FrameFeedChanges == 1, "it asked the engine about the new picture");
        await feed.Settled;
        Assert.Equal(FrameFeedStatus.Running, feed.Status);
    }

    [Fact]
    public async Task A_failure_arriving_while_the_window_opens_again_is_about_the_old_picture_and_ignored()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        using var feed = await RunningFeedAsync(harness, FrameFeedChoice.Source("Cam"));
        var before = FeedId(engine);
        using var heard = new SemaphoreSlim(0);
        harness.Supervisor.Current!.Channel.EventReceived += (type, _) =>
        {
            if (type == EngineProtocol.FrameFeedChanged)
            {
                heard.Release();
            }
        };

        // It arrives, and has been read, while the new memory is being handed over.
        engine.CopyingHandle = copy =>
        {
            if (copy == 3)
            {
                Says(engine, before, found: true, failed: true);
                Assert.True(heard.Wait(TimeSpan.FromSeconds(10)), "the failure should have arrived");
            }
        };
        using var memory = MemoryMappedFile.CreateNew(null, 4096);
        feed.SetBuffer(BufferIn(memory));
        await harness.WaitUntilAsync(() => engine.FrameFeedStarts == 2, "it handed over the new memory");
        await feed.Settled;
        Assert.Equal(FrameFeedStatus.Running, feed.Status);
    }

    [Fact]
    public async Task Once_disposed_it_ignores_the_window()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        var feed = NewFeed(harness);

        feed.Dispose();
        feed.SetChoice(FrameFeedChoice.Source("Cam"));
        feed.SetMaxSize(1280, 720);
        feed.SetBuffer(Buffer);
        await feed.Settled;

        Assert.Equal(0, Starts(engine));
        Assert.Equal(FrameFeedStatus.Off, feed.Status);
        Assert.Throws<ArgumentNullException>(() => feed.SetChoice(null!));
    }

    private static EngineFrameFeedService NewFeed(EngineTestHarness harness) =>
        new(harness.Supervisor, NullLogger<EngineFrameFeedService>.Instance);

    private async Task<EngineFrameFeedService> RunningFeedAsync(EngineTestHarness harness, FrameFeedChoice choice)
    {
        var feed = NewFeed(harness);
        feed.SetChoice(choice);
        feed.SetMaxSize(1280, 720);
        feed.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => feed.Status == FrameFeedStatus.Running, "the engine draws the window");
        await feed.Settled;
        return feed;
    }

    /// <summary>Every EngineStartFrameFeed it was sent, refused ones too.</summary>
    private static int Starts(FakeEngineProcess engine) => engine.RequestTypes.Count(t => t == EngineProtocol.StartFrameFeed);

    /// <summary>The window popped out again: new memory, the same event.</summary>
    private FrameFeedBufferInfo BufferIn(MemoryMappedFile memory) =>
        new(memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), 4096, 640, 360, _signal.SafeWaitHandle.DangerousGetHandle());

    /// <summary>The number the latest EngineStartFrameFeed gave its picture.</summary>
    private static long FeedId(FakeEngineProcess engine) =>
        engine.LastHandled(EngineProtocol.StartFrameFeed)!.Value.GetProperty("feed").GetInt64();

    /// <summary>What the engine says about the picture without being asked.</summary>
    private static void Says(FakeEngineProcess engine, long feed, bool found, bool failed = false)
    {
        var data = new JsonObject { ["feed"] = feed, ["found"] = found, ["sourceName"] = "Cam" };
        if (failed)
        {
            data["failed"] = true;
        }

        Assert.True(engine.SendEvent(EngineProtocol.FrameFeedChanged, data), "the engine should be connected");
    }

    [LibraryImport("kernelbase.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CompareObjectHandles(IntPtr first, IntPtr second);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(IntPtr handle, out uint flags);
}
