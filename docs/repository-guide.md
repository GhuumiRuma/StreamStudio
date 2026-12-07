# How to read Stream Studio

Start with the three drawings below, then open the [file-by-file atlas](atlas/README.md). Each atlas page links to the actual files, grouped by directory. Use **Ctrl+F** within a project page to find a class, file name, or asset. You don't need to install the app to follow the tour.

## 1. Find the process that owns the behavior

```mermaid
flowchart LR
    subgraph Desktop["Desktop process"]
        UI["App: WPF window + Blazor pages"] --> Core["Core: state and services"]
        Core --> Overlay["Overlay: local web server and renderer"]
    end
    Core <-->|commands and events via named pipe| Engine["Engine: libobs capture and encoding"]
    Engine -->|preview frames via shared memory| UI
    Engine -->|encoded stream| Relay["MediaMTX + FFmpeg"]
    Relay --> Dest["Selected streaming destinations"]
    Core -. optional .-> Cloud["CloudLibrary: remote media storage API"]
    StorageBuddy["StorageBuddy: Windows + Android MAUI client"] -->|direct authenticated requests| Azure["Configured Azure Blob container"]
```

Arrows show runtime communication, **not** project references. Start at [Program.Main](../src/StreamStudio.App/Program.cs) for startup: it handles install/update callbacks and single-instance ownership before creating the WPF app. Then read [AppHost.Build](../src/StreamStudio.App/Hosting/AppHost.cs). It registers the Core services and hosts the overlay on loopback; the UI and overlay share services rather than running two copies of the studio state.

StorageBuddy has its own runtime and project boundary. Its platform-neutral [Core](../src/StreamStudio.StorageBuddy.Core) owns Blob naming and transfer rules, while the [MAUI app](../src/StreamStudio.StorageBuddy.App) owns Microsoft sign-in, secure device storage, file pickers, and the shared Windows/Android UI. It does not call Stream Studio's cloud-library broker and does not read Stream Studio or ReelForge local libraries.

The [engine contracts](../src/StreamStudio.Engine.Contracts) define the messages and buffer layouts both processes understand. The [cloud contracts](../src/StreamStudio.CloudLibrary.Contracts) serve the desktop cloud client and its separate Azure service. The [Kick webhook](../src/StreamStudio.KickWebhook) is a separate service too, not the video relay. Use the [solution](../StreamStudio.slnx) to open the projects together, and each project's `.csproj` to see its actual build dependencies.

## 2. Follow one feature through the classes: the live picture

The interesting question is **how pixels reach a Blazor page without making Blazor render 30 times a second**. Start at the visible result and work backward. These are selected relationships on the built-in engine's fast preview path, not every implementation of preview.

```mermaid
classDiagram
    LivePicture --> LivePictureCanvas : chooses fast preview
    LivePictureCanvas --> IEnginePreview : leases preview while visible
    EnginePreviewService ..|> IEnginePreview
    WebViewPreviewBridge --> IEnginePreview : supplies buffer handle
    PreviewRenderer --|> MainRenderedHook
    PreviewRenderer --> StagingRing : stages rendered pixels
    PreviewRenderer --> PreviewBufferWriter : publishes a frame
    PreviewBufferWriter --> PreviewBufferLayout : uses shared format
```

| Read in this order | What to look for |
|---|---|
| [LivePicture.razor](../src/StreamStudio.App/Components/Studio/LivePicture.razor) | Find `_useCanvas`. The component chooses a canvas or a snapshot image; not every scene or engine mode uses the fast path. The preview itself is distinct from the scene sent to viewers. |
| [LivePictureCanvas.razor](../src/StreamStudio.App/Components/Studio/LivePictureCanvas.razor) | Compare `OnInitialized`, `OnAfterRenderAsync`, and `DisposeAsync`: acquire a preview lease, attach a script once the canvas exists, then detach and release the lease when the component goes away. |
| [WebViewPreviewBridge.cs](../src/StreamStudio.App/Shell/WebViewPreviewBridge.cs) and [EnginePreview.cs](../src/StreamStudio.Core/Engine/EnginePreview.cs) | The Windows bridge creates the shared buffer and gives the page **read-only** access. The Core service manages its own handle and the request to use it. Look for `SetBuffer`; it is the handoff between those responsibilities. |
| [PreviewRenderer.cs](../src/StreamStudio.Engine/Runtime/PreviewRenderer.cs) and [PreviewBufferLayout.cs](../src/StreamStudio.Engine.Contracts/Preview/PreviewBufferLayout.cs) | On the engine side the renderer stages a smaller copy of the output and publishes it. The layout describes where the header and frame slots live. A change to that format affects readers as well as writers. |
| [engine-preview.js](../src/StreamStudio.App/wwwroot/js/engine-preview.js) | Read `readFrame`. A writer can start changing a slot while the page is copying it; sequence numbers let the reader reject that copy instead of showing a partly updated picture. |
| [C# buffer tests](../tests/StreamStudio.Engine.Tests/PreviewBufferTests.cs) and [JavaScript reader tests](../tests/StreamStudio.IntegrationTests/EnginePreview/engine-preview.test.mjs) | Read a test on each side before changing the layout. One set describes what the producer writes; the other exercises what the page does with those bytes. |

## 3. Find the source asset, not a build output

```mermaid
flowchart LR
    Razor["Component.razor + .razor.css"] --> Page["Blazor page"]
    AppWeb["App/wwwroot: HTML, CSS, JS"] --> Page
    Icons["App/Assets: .ico"] --> Shell["Windows app and tray"]
    OverlayWeb["Overlay/wwwroot: CSS, JS, SVG"] --> Browser["On-stream browser source"]
    OverlayWeb --> InApp["In-app overlay preview"]
    Models["Engine/Makeup/Models: .onnx"] --> Engine["Embedded in the engine"]
    Pins["Core/Tools: tool manifest"] --> Downloads["External runtime downloads"]
```

| If you want to change... | Edit here and follow through |
|---|---|
| One control's appearance | Open its `.razor` markup and sibling `.razor.css`. For example, [LivePictureCanvas](../src/StreamStudio.App/Components/Studio/LivePictureCanvas.razor.css) styles the canvas and its placeholder. Shared app styles and browser scripts are in [App/wwwroot](../src/StreamStudio.App/wwwroot). |
| What the audience sees on an overlay | Start in [Overlay/wwwroot](../src/StreamStudio.Overlay/wwwroot). The [overlay project file](../src/StreamStudio.Overlay/StreamStudio.Overlay.csproj) serves the same sources as embedded files to OBS and static web assets to the in-app preview. Don't patch one compiled copy. |
| Window or tray icons | Look in [App/Assets](../src/StreamStudio.App/Assets), then read [the icon builder](../build/make-icon.ps1), [the app project](../src/StreamStudio.App/StreamStudio.App.csproj), and [TrayIconService](../src/StreamStudio.App/Shell/TrayIconService.cs) to distinguish the executable icon from the status icon. |
| A face model or streaming runtime | The two [ONNX models](../src/StreamStudio.Engine/Makeup/Models) are embedded by the [engine project](../src/StreamStudio.Engine/StreamStudio.Engine.csproj). OBS, FFmpeg and MediaMTX are downloaded separately; [ToolManifest](../src/StreamStudio.Core/Tools/ToolManifest.cs) records their versions and fingerprints. Check [third-party notices](../THIRD-PARTY-NOTICES.md) before replacing any of them. |
| A screenshot for the portfolio | [ScreenshotTourTests](../tests/StreamStudio.IntegrationTests/Shell/ScreenshotTourTests.cs) already stages Studio, move-and-resize, and TikTok framing. Use the screenshot instructions in the [developer manual](../MANUAL.md#for-developers). Use fictional media and inspect the whole frame before sharing it. |

## 4. Read any other file in context

1. **Find its owner.** Open the [atlas](atlas/README.md) and pick a project. `src` contains shipping code and service implementations; `tests` also contains fakes, fixtures, and small programs launched by tests. A file in a test folder is not necessarily a shipped feature.
2. **Read the declaration, not just the filename.** In C#, `<summary>` explains intent, and `: IFoo` identifies an interface a class implements. A `partial` class spans files: for example, [ObsStudioService.Items.cs](../src/StreamStudio.Core/Obs/ObsStudioService.Items.cs) contains scene-item operations, not a second studio service. Search the type name to see its other parts.
3. **Follow one action.** For a screen, start at `@page` or its component, find an `@inject` dependency and the click handler, then use **Go to Implementation** on the interface. In [AppHost](../src/StreamStudio.App/Hosting/AppHost.cs), follow the appropriate `AddStreamStudio...` registration if multiple implementations exist. For a binary asset use **Find in Files** on its exact filename, including `.csproj` files, instead of trying to open it as text.
4. **Read the behavior in a test.** Search the type name in `tests`, then read the setup, action, and assertions in one example. Unit tests isolate the behavior; shell tests show how the user reaches it. For a new explanatory comment, record an invariant or a surprising constraint (like the read-only preview buffer), not a restatement of the next line.

For example, from the repository root in PowerShell:

```powershell
git ls-files '*Preview*'                        # Which tracked files belong to this feature?
git grep -n -F 'IEnginePreview' -- src          # Who asks for it, registers it, or implements it?
git grep -n -F 'PreviewBufferLayout' -- tests   # What assumptions do its tests protect?
```

The [contributor guide](../CONTRIBUTING.md) explains how to build and run the tests. The atlas is generated from tracked files and their source, not a hand-maintained list. After adding a file to Git or changing an indexed declaration or comment, run `node build/repository-atlas.mjs` from the root and review the documentation diff. Run `node build/repository-atlas.mjs --check` to check for drift without writing. Generated atlas pages exclude themselves.
