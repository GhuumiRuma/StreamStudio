using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>The live picture's shared memory: given to each engine once, drawn only while someone can see it.</summary>
public sealed partial class EnginePreviewServiceTests : IDisposable
{
    private readonly MemoryMappedFile _memory = MemoryMappedFile.CreateNew(null, 4096);

    private PreviewBufferInfo Buffer => new(_memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), 6_220_856, 960, 540);

    public void Dispose() => _memory.Dispose();

    [Fact]
    public async Task SharesTheMemoryOnceAndDrawsOnlyWhileACanvasIsOnScreen()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        var visibility = new TestVisibility();
        using var preview = new EnginePreviewService(harness.Supervisor, visibility, NullLogger<EnginePreviewService>.Instance);

        preview.SetBuffer(Buffer);
        await harness.WaitUntilAsync(() => preview.Available, "the engine got the memory");
        Assert.Equal(1, engine.PreviewAttaches);
        Assert.False(engine.PreviewActive);

        var canvas = preview.Show();
        await harness.WaitUntilAsync(() => engine.PreviewActive == true, "a canvas is on screen");

        visibility.SetVisible(false);
        await harness.WaitUntilAsync(() => engine.PreviewActive == false, "the window was hidden");
        visibility.SetVisible(true);
        await harness.WaitUntilAsync(() => engine.PreviewActive == true, "the window came back");

        var second = preview.Show();
        canvas.Dispose();
        await preview.Settled;
        Assert.True(engine.PreviewActive);
        second.Dispose();
        second.Dispose();
        await harness.WaitUntilAsync(() => engine.PreviewActive == false, "the last canvas went away");

        Assert.Equal(1, engine.PreviewAttaches);
        Assert.True(preview.Available);
    }

    [Fact]
    public async Task GivesTheMemoryToTheEngineThatReplacesOneThatStopped()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        using var preview = new EnginePreviewService(harness.Supervisor, new TestVisibility(), NullLogger<EnginePreviewService>.Instance);
        preview.SetBuffer(Buffer);
        using var canvas = preview.Show();
        var first = harness.Launcher.Latest!;
        await harness.WaitUntilAsync(() => first.PreviewActive == true, "the first engine draws");

        first.Crash();
        var second = await harness.WaitForRunningEngineAsync(2);

        await harness.WaitUntilAsync(() => second.PreviewActive == true && preview.Available, "the new engine draws");
        Assert.Equal(1, second.PreviewAttaches);
    }

    [Fact]
    public async Task FallsBackToSnapshotsWhenTheEngineRefusesTheMemory()
    {
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { AttachPreviewFailure = "The preview buffer is too small for that picture size." };
        await harness.StartRunningAsync();
        using var preview = new EnginePreviewService(harness.Supervisor, new TestVisibility(), NullLogger<EnginePreviewService>.Instance);
        var changes = 0;
        preview.Changed += (_, _) => Interlocked.Increment(ref changes);

        preview.SetBuffer(Buffer);
        using var canvas = preview.Show();
        await harness.WaitUntilAsync(() => harness.Launcher.Latest!.RequestTypes.Contains("EngineAttachPreview"), "it asked");
        await preview.Settled;

        Assert.False(preview.Available);
        Assert.Equal(0, changes);
        Assert.Null(harness.Launcher.Latest!.PreviewActive);
    }

    [Fact]
    public async Task IsUnavailableWithoutAnEngineOrMemory()
    {
        await using var harness = new EngineTestHarness();
        using var preview = new EnginePreviewService(harness.Supervisor, new TestVisibility(), NullLogger<EnginePreviewService>.Instance);

        using var canvas = preview.Show();
        preview.SetBuffer(Buffer);
        await preview.Settled;
        Assert.False(preview.Available);

        await harness.StartRunningAsync();
        await harness.WaitUntilAsync(() => preview.Available, "the engine started");

        preview.SetBuffer(null);
        await harness.WaitUntilAsync(() => !preview.Available, "the window's memory went away");
    }

    [Fact]
    public async Task KeepsItsOwnHandleSoTheWindowCanLetGoOfItsOwn()
    {
        await using var harness = new EngineTestHarness();
        await harness.StartRunningAsync();
        using var preview = new EnginePreviewService(harness.Supervisor, new TestVisibility(), NullLogger<EnginePreviewService>.Instance);
        using var window = MemoryMappedFile.CreateNew(null, 4096);
        var windowHandle = window.SafeMemoryMappedFileHandle.DangerousGetHandle();

        preview.SetBuffer(new PreviewBufferInfo(windowHandle, 4096, 960, 540));
        await harness.WaitUntilAsync(() => preview.Available, "the engine got the memory");

        // The fake engine "receives" the handle value it was given, which is the service's own copy.
        var given = new IntPtr(harness.Launcher.Latest!.LastHandled(EngineProtocol.AttachPreview)!.Value.GetProperty("handle").GetInt64());
        Assert.NotEqual(windowHandle, given);
        Assert.True(CompareObjectHandles(windowHandle, given), "it should be the same memory");

        window.Dispose();
        Assert.True(GetHandleInformation(given, out _), "the service's copy should outlive the window's handle");
    }

    [Theory]
    [InlineData(null, false, null, true)]
    [InlineData("Just Chatting", false, null, true)]
    [InlineData("Browser", false, null, false)]
    [InlineData(null, true, "Browser", false)]
    [InlineData("Browser", true, "Browser", true)]
    [InlineData("Just Chatting", true, "Browser", false)]
    public void UsesTheEnginePictureOnlyForTheSceneTheEngineDraws(string? sceneName, bool studioMode, string? previewScene, bool expected)
    {
        var state = ObsStudioState.Disconnected("Stream Studio Overlay") with
        {
            Connected = true,
            ProgramScene = "Just Chatting",
            StudioMode = studioMode,
            PreviewScene = previewScene,
        };

        Assert.Equal(expected, EnginePicture.Shows(state, sceneName));
        Assert.False(EnginePicture.Shows(state with { Connected = false }, sceneName));
    }

    [LibraryImport("kernelbase.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CompareObjectHandles(IntPtr first, IntPtr second);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(IntPtr handle, out uint flags);
}
