# Contributing to Stream Studio

Thanks for wanting to help! Bug reports, ideas, fixes and new features are all welcome, and you don't need to be an expert. Not sure if something is a bug or a good idea? Open an issue anyway and say so.

## Ways to help

- **Found a bug?** Open an issue with the **Bug report** form.
- **Have an idea?** Open an issue with the **Feature request** form.
- **Found a security problem?** Please don't open an issue. See [SECURITY.md](SECURITY.md).
- **Want to change the code?** Read on, then open a pull request. For anything big, open an issue first so we can agree on the idea before you spend time on it.

## Build and test

Stream Studio is a **Windows** app (WPF, WebView2 and Windows DPAPI). You need **Windows** and the **.NET 10 SDK**; the Windows-only parts need Windows to build. Run these from the repo root (the solution is `StreamStudio.slnx`):

```powershell
dotnet build StreamStudio.slnx
dotnet test --solution StreamStudio.slnx
dotnet run --project src/StreamStudio.App
```

- The tests use xUnit v3 on the Microsoft.Testing.Platform runner, which `global.json` turns on.
- The slow end-to-end tests are **off by default**. They start real MediaMTX, FFmpeg and Edge, so they only run when you set `STREAMSTUDIO_INTEGRATION=1`, and some need extra downloads. You don't need them for most changes. The [developer section of the manual](MANUAL.md#for-developers) says what each one needs.
- To try the app without touching your real settings, set `STREAMSTUDIO_DATA_ROOT` to an empty scratch folder before `dotnet run`.
- Packages only come from nuget.org (`NuGet.Config`), and CI fails if a package has a known high or critical vulnerability: update it in `Directory.Packages.props`.
- The page scripts also have Node tests (`*.test.mjs` under `tests`). CI runs them. To run them yourself, install Node (22.18 or newer, which can run the TypeScript guard file one of them imports) and use CI's command from the repo root:

```powershell
node --test (Get-ChildItem tests -Recurse -Filter *.test.mjs | Where-Object FullName -notmatch '\\(bin|obj)\\' | ForEach-Object FullName)
```

## Where things live

New here? The [illustrated repository guide](docs/repository-guide.md) explains how to follow a class across projects, locate the assets it uses, and look up a tracked file.

| Folder | What's in it |
|---|---|
| `src\StreamStudio.App` | The Windows app: the WPF window, tray icon, hotkeys and the Blazor pages you see. A page drawn from a page model derives from `ModelComponent<TModel>`, and copies `Model.State` once at the start of each render. Another component that listens to services derives from `SubscribingComponent`: `Watch` draws it again on a change, `Listen` runs other work, and both stop when it goes. `JsModule` loads a page script, calls it while the component is on the page and lets it go; its Try calls, like letting go, don't throw when the page has gone, and once it's let go of no call reaches the page. |
| `src\StreamStudio.Core` | The brains: settings, secrets, Twitch, alerts, chat, the relay, tool downloads and more. See the table below. |
| `src\StreamStudio.Engine` | The built-in video engine: a windowless process that runs libobs. `Frontend\ObsRef.cs` has `ObsRef<TKind>`, one libobs reference it owns (`SourceRef`, `SceneRef`, `DataRef` and the rest are its names), and `RefList<T>`, a list of them that `ObsEnum` returns: dispose it with `using`. In `Runtime\`, the stream and the recording derive from `ObsOutputBase` (signals, `EncoderSet`, letting go in order), and the preview and the camera window from `MainRenderedHook`, copying their picture through a `StagingRing`. |
| `src\StreamStudio.Engine.Contracts` | What the app and the engine share (their pipe protocol, for example). `Json\JsonRead` reads one field of a JSON object without throwing; each reader is named for what it gives back for a missing or odd value. |
| `src\StreamStudio.Overlay` | The overlay server and renderer that show up on stream. |
| `tests\StreamStudio.Core.Tests` | Fast unit tests. Its folders mirror `StreamStudio.Core`. |
| `tests\StreamStudio.Overlay.Tests`, `tests\StreamStudio.Engine.Tests` | More unit tests. |
| `tests\StreamStudio.IntegrationTests` | The slow end-to-end tests (off by default), the Node page-script tests, and always-on tests of two app types it links in (`ReconcilingWindowHost` and `JsModule`). |
| `tests\StreamStudio.TestGame`, `tests\StreamStudio.VelopackUpdateTestApp` | Small helper apps used by some tests. |
| `build\` | `package.ps1` builds the installer (see [Packaging](MANUAL.md#packaging)). `reelforge.ps1` builds the bundled video editor. `github-security.ps1` checks the repository's GitHub security settings (the owner runs it). `make-icon.ps1` makes the app icon. |
| `.github\` | The CI, release and code-scanning workflows, the issue forms and the pull request template. Pin every action to a full commit hash with its version in a comment, like the ones already there (Dependabot keeps them current). |

Inside `src\StreamStudio.Core`, a folder and its namespace match (`History\` is `StreamStudio.Core.History`):

| Folder | What's in it |
|---|---|
| `Common\` | Building blocks the other folders share: `INotifyChanged` (every service and page model with a `Changed` event), `ObservableState<T>` (a value changed whole under one lock, with `Changed` raised after the lock), `SafeEvents` (raising an event so a listener that throws can't break the code that raised it), `BackoffSchedule`, `IoRetry`, `FileHash`, `SafeFile`, `UniqueNames`, and `ServiceForwarding` (`AddSingletonAs`). |
| `Alerts\`, `Chat\`, `Sounds\`, `Camera\`, `FaceLooks\` | Alerts, the chat feed, the soundboard (`Sounds\Recorder\` is the voice recorder), the camera window and face looks. |
| `Audio\` | Small sound-file helpers: `WavFile`, `AudioResampler`, `Waveform`. |
| `Platforms\Twitch\` | Twitch: `TwitchAccount` (one class in partial files: `.Connect`, `.Session`), its API, and `Chat\` for Twitch chat. `TwitchRetry.UntilSettledAsync` asks Twitch again until an answer settles it. |
| `Engine\`, `Obs\` | The built-in engine's client side, and the OBS side. `Obs\Requests\` has one small record per OBS request, sent with `SendAsync` (a record also goes in a batch); `ObsFilterCommands` lists, makes, switches, moves and removes filters. `Engine\Import\` brings scenes over from OBS or Streamlabs (`SceneImportComparer` is split into named steps). |
| `Studio\`, `Layouts\`, `Hotkeys\` | The studio's scenes and items, saved layouts, and keyboard shortcuts. |
| `History\` | The one undo history: every user action records its undo here. What the Recent changes list says lives in `Presentation\Changes\HistoryWords.cs`. `SavedLibraryChanges<TItem>` records saving, renaming and deleting in My layouts and My looks. |
| `Presentation\` | The words and page models for each screen, in one folder per screen (`Presentation\Studio\`, `Presentation\Settings\`, `Presentation\GoLive\`, and so on). Page models such as `AddSourceModel` and `ArrangeToolsModel` derive from `PageModel<TState>` and hold a page's state; the Razor pages only draw it. Pages share `FormValues` (reading what a field sent, with numbers read the way the browser sends them on every PC), `Tools\StageItemList<T>` (adding, picking, copying and deleting goals, timers, texts, stickers, screens and sounds) and `Studio\SavedLibraryModel<TItem>` (the menus and names of My layouts and My looks). |
| `Recording\` | The recordings library: `RecordingLibrary` (the face), `RecordingIndexStore` and `RecordingImporter`, plus clips and the recorders. |
| `Tools\` | Downloading and installing the helper programs: `ToolsManager` (the face), `ToolDownloader`, `ToolInstaller`, `ToolVerifier` and `ToolStatusTracker`. |
| `Relay\` | Sending the stream on to other places (MediaMTX, FFmpeg, LAN ingest). |
| `Settings\`, `Security\`, `Storage\` | Saved settings, secrets and masking, and file helpers (`AtomicFile`, `PathGuard`, `JsonFile`, `AppPaths`). `Storage\` also holds what every saved file is built on: `JsonStateStore<TState>` for a whole state in one file (settings, the studio, ShallotStudio) and `NamedItemLibrary<TItem>` (`INamedItemLibrary<TItem>`) for things saved by name ("My layouts", "My looks"). |
| `Logging\`, `Processes\`, `Shell\` | Logs and crash reports, helper programs (`HelperProcesses` ties them to the app, `IToolRunner` runs one and waits, `ProcessKill` ends one), and quit, window-placement and page-safety logic that doesn't need Windows. `Shell\` also has `PopOutWindowController<TState>`, the base of the chat window's, the soundboard's and the camera window's controllers, each listed with `AddRestorableWindow` so it opens again at start and closes for quit; in the app, their windows are shown by a `ReconcilingWindowHost<TWindow, TState>`, and the chat window and soundboard derive from `OverlayGameWindow`. |

Each folder with services has a `*Registration.cs` that adds them to the app's service list (for example `src\StreamStudio.Core\History\UndoRegistration.cs`). A singleton that serves several interfaces is registered once and forwarded with `AddSingletonAs<Implementation, IService>()`. `src\StreamStudio.App\Hosting\ShellRegistration.cs` adds the Windows parts, and `src\StreamStudio.Overlay\OverlayRegistration.cs` adds the overlay server. `OverlayHub` is split into partial files by concern (`OverlayHub.Sounds.cs`, `OverlayHub.Shows.cs`, `OverlayHub.GoalsAndTimers.cs`, `OverlayHub.Broadcast.cs`); its in-app previews and their sound player are each a `SubscriberSet<T>`.

## Shared building blocks

A new feature builds on the same types as the ones already there, so they all behave alike and a fix in one reaches the rest.

| When a feature... | ...it uses |
|---|---|
| saves its state in one file | `JsonStateStore<TState>`, which the rest of the code reads through `IStateSource<TState>` |
| saves things by name ("My layouts") | `NamedItemLibrary<TItem>`, with `SavedLibraryChanges<TItem>` for undo and `SavedLibraryModel<TItem>` for its menus |
| has a value that changes on more than one thread | `ObservableState<T>`, shown to others as `INotifyChanged`, with its events raised through `SafeEvents` |
| has a page | a `PageModel<TState>`, drawn by a `ModelComponent<TModel>`; another component that listens to services derives from `SubscribingComponent` |
| talks to a page script | `JsModule`: its Try calls while the component is on the page, `ReleaseAsync` (with its last call, such as "detach") when it goes |
| reads form fields | `FormValues` |
| keeps a list of studio things | `StudioItemList<T>`, or `StageItemList<T>` for things on the stage (`IStageItem`) |
| opens a window of its own | `PopOutWindowController<TState>`, listed with `AddRestorableWindow` and shown by a `ReconcilingWindowHost<TWindow, TState>`; a window over a game derives from `OverlayGameWindow`, and Windows calls for it go through `User32` |
| asks OBS for something | a record in `Obs\Requests\` (an `IObsRequest<TResponse>`), sent with `SendAsync`; filters go through `ObsFilterCommands` |
| reads a JSON field | `JsonRead` |
| asks Twitch until an answer settles it | `TwitchRetry.UntilSettledAsync` |
| holds libobs objects (in the engine) | `ObsRef<TKind>` and `RefList<T>`; an output derives from `ObsOutputBase`, and a picture copied off the GPU goes through `MainRenderedHook` and a `StagingRing` |
| feeds the overlay's in-app previews | `SubscriberSet<T>` |

The rules that go with them:

- A change that depends on the current state goes through `Update(s => s with { ... })` (on an `ObservableState<T>` or a `PageModel<TState>`): never read the state and write a copy in a second step, so two changes can't undo each other. `Changed` is raised after the lock is let go.
- A page copies `Model.State` once, at the start of each render (`@{ _snapshot = Model.State; }`), and draws that copy. `RazorSnapshotGuardTests` checks this.
- Never use `ConfigureAwait(false)` in `StreamStudio.Engine`: its code runs on the engine's one thread (`EngineDispatcher`) and has to come back to it.
- C# doesn't allow an `[UnmanagedCallersOnly]` method in a generic type, so libobs's callbacks stay in classes that aren't generic (`ObsEnum`, `ObsOutputBase`, `MainRenderedHook`), even when the code around them is.

## Code and test style

The `.editorconfig` at the root writes the main rules down for your editor. They're only suggestions: none of them warns or fails a build, and there's no extra analyzer package. So the simple rule is still: **match the code around you.** This is what the code does today:

- C# with nullable reference types on, **file-scoped namespaces**, 4 spaces (no tabs), braces on their own line, and a newline at the end of the file (a few older files are missing it; your editor adds it when you save one). A short statement can sit on its line without braces (`if (x) return;`).
- PascalCase names, and private fields are `_camelCase`. Async methods end in `Async` (an `async void` event handler keeps its `On...` name). Classes are `sealed` (and `internal` unless they need to be public). Services are interfaces, like `ISecretStore`, so tests can swap in fakes.
- Package versions live in one place, `Directory.Packages.props`. Add a new package's version there, not in the project file.
- Add a short `///` comment only where something isn't obvious. Try not to add compiler warnings.
- A lock is a `System.Threading.Lock`, used only in `lock` statements. It stays an `object` only where it's handed on as one (to `ObservableState<T>`, say) or used with `Monitor`.
- Events are `EventHandler` or `EventHandler<T>`. The exceptions can't use one or don't need a sender: `IAudioInput.Packet` hands over a `ReadOnlySpan<byte>` (its own `AudioPacketHandler`), and `EngineChannel`'s events and a few callbacks inside the engine and the overlay are `Action`. An `async void` event handler catches and logs everything, because an exception that escapes it shows an error or closes the app (ReelForge's editor window is the exception: its message, Open and Closing handlers catch only the failures they expect).
- Words on screen are plain, friendly and in the second person ("you"): say what happened and what to do next (see [PRODUCT.md](PRODUCT.md)). Text shown with the built-in video engine must not say "OBS"; `BuiltInObsWordingGuardTests` checks that.
- Tests use **xUnit v3** (`[Fact]`, and `[Theory]` with `[InlineData]`). A test class is named `SomethingTests` and sits in a folder that matches the code it tests. A test name reads like a sentence about what should happen, for example `RoundTripsEncryptedSecretsAndRaisesChanged`.
- Tests stay on your own PC: use a temp folder (`AppPaths.ForRoot(...)`, cleaned up afterwards), `FakeTimeProvider` instead of the real clock, and the fakes that already exist (such as `FakeObsServer`, or `InMemorySettings` and `InMemoryStudio` for settings and the studio) instead of the internet or a real Twitch account.
- The app's page is served with a browser sandbox (`PageSandbox`) that doesn't allow new windows, popups, `alert`, `confirm`, `prompt`, printing or downloads, so none of those work on a page. A link that leaves the app has to go through `IShellService.OpenExternal`, which checks it first. If a change really needs one of them, say so in your pull request instead of just adding it to the sandbox.

## Making a change

1. Fork the repository and make a branch for your change.
2. Keep it **small and focused**: one fix or one feature per pull request, with no unrelated clean-ups mixed in.
3. **Add or update tests.** A bug fix should come with a test that fails without the fix.
4. Run the build and the tests (see above) and make sure they pass. CI runs them on every pull request.
5. If people will notice your change, update the [user manual](MANUAL.md) and add screenshots to your pull request. Update the [overview](README.md) if the first-run path or project description changes.
6. Open a pull request and fill in the checklist. Say what changed and why.
7. Adding a library or a file that someone else made? Check its licence works with the GPL, and add it to [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Keep secrets and personal data out

Never put any of these in a commit, test, screenshot, issue or pull request: Twitch tokens, stream keys, passwords, a real `secrets.dat`, an overlay link with `token=` in it, or personal information (real names, emails, channel names, or file paths from your PC). Use made-up names and obviously fake values in tests and screenshots. If you spot something real in the repository, tell us privately (see [SECURITY.md](SECURITY.md)).

## Running your own copy / forks

> **Twitch only lets an app use its own Client ID.** If you fork Stream Studio, or make a build with a different name or look, you must register **your own Twitch app** and use its Client ID. Twitch doesn't allow one Client ID to be shared between different apps.

1. Register an app at [dev.twitch.tv/console/apps](https://dev.twitch.tv/console/apps). Twitch needs two-step login on your account first.
   - **Client Type:** **Public**. Twitch can't change this later.
   - **OAuth Redirect URL:** `http://localhost`. Twitch needs one, but the sign-in doesn't use it.
   - **Category:** **Broadcaster Suite** (or **Other**).
2. Copy the app's **Client ID**.
3. In `src\StreamStudio.Core\Platforms\Twitch\TwitchIds.cs`, replace the value of `TwitchClientId.BuiltIn` with your Client ID.
4. Build and run as usual.

A Client ID isn't a secret, so it's fine in your fork's code. **Never put a Client Secret in the code, the settings or a commit.** Stream Studio signs in with Twitch's Device Code flow, which a Public app uses without one.

## Licence

Stream Studio is free software under the **GNU General Public License, version 3 or later** (see [LICENSE](LICENSE)). When you contribute, you agree that your work is shared under that same licence.
