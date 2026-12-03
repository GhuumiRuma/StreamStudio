# Slice 0: shared creator library

## Acceptance target

Produce one versioned, app-neutral manifest that can describe:

- a finalized StreamStudio recording, clip, or ReelForge export;
- sound and image assets accepted by both apps;
- a ReelForge project with all source-media dependencies; and
- a conflict base so project saves cannot silently overwrite one another.

Slice 0 does not sign in, upload, register Azure resources, change privacy claims in a shipped build, or add cloud UI. (Later slices on the `ghuumiruma-cloud-library-uploads` branch add the broker, upload client, sync engine, sign-in, the Cloud library page and the privacy notice.)
The current local behavior must remain unchanged.

## Pinned baselines

| Repository | Revision | Meaning |
|---|---|---|
| `GhuumiRuma/StreamStudio` | `8120fcc` | StreamStudio worktree baseline for this slice. |
| `GhuumiRuma/reelforge` | `2a1f7788618538fcfcfca06b786e6fbcd93d9612` | Standalone/current project serializer baseline used for the compatibility fixture. |
| `GhuumiRuma/reelforge` | `ea21949a77bb3ecef5606b51d4fbea5e59953d21` | Revision currently downloaded and bundled by `build/reelforge.ps1`. |

The bundled revision is the desktop compatibility baseline even if the standalone ReelForge `main` branch is newer.
Before Slice 2, the embed pin and the new portable-project reader must be brought to the same tested ReelForge commit.
The fixture's raw SHA-256 is `f723f3d3433e75b50e8b17ecb0b917abe49bdb99bb234e38751098cba95df0c7`.

## StreamStudio traces

### Large video

1. Offline recording writes `Video-*.mp4` in `AppPaths.StreamRecordingsDir`
   (`Recording/OfflineRecording.cs:StartAsync`).
2. Stream recording writes `Stream-*.mp4` there and marks it completed only after a successful stop
   (`Recording/StreamRecording.cs:MonitorAsync`).
3. A five-minute stream clip is encoded to a `.partial` file and atomically moved into `AppPaths.StreamClipsDir`
   (`Recording/StreamRecording.cs:ClipAsync`).
4. `IStreamRecording.Files()` lists only finished `*.mp4` files plus clips for the Recordings page.

**Boundary:** cloud publishing accepts a finalized MP4 from the two video folders. It must stream/hash the file and must
not use `IMediaLibrary`, whose 50 MiB WebM sticker limit is for small overlay media. A received cloud video is first
downloaded to a managed temporary location, hash-verified, then atomically placed in the appropriate library folder.

`RecordingDetails` is a StreamStudio-only sidecar containing a voice-track flag and marked times. The initial
StreamStudio-to-ReelForge handoff consumes those into an edit plan. It is not a ReelForge dependency and is not part of
the first portable project format.

### Local ReelForge handoff

1. `ReelForgeEditor.OpenAsync` accepts an MP4 path, commentary cut segments and a project name.
2. `build/ReelForgeBridge.ts` saves the current local project, creates a new ReelForge project, imports the native
   `File`, inserts the video, applies the cut plan, and calls `saveProject`.
3. The desktop host waits for an IndexedDB save before considering the import complete or closing the window.
4. Sounds are resolved to safe local files by `SoundboardSoundFiles` and passed to the same bridge through a file
   input.

**Boundary:** retain this direct local handoff. Cloud authentication and a cloud round trip must not be required on the
same PC. A received asset must be materialized and imported through the normal validation path; the editor JavaScript
must never receive a desktop account token or an absolute cloud-cache path outside the editor's data origin.

### Small sound and image media

`MediaLibrary` stores content-validated audio, images and WebM under random `MediaIds` in
`%APPDATA%\StreamStudio\media`. Soundboard items keep only the media ID and optional original display name in
`StudioState`. Images/stickers use the same model.

**Boundary:** cloud metadata must not serialize `StudioState`, OBS settings, media IDs as remote identity, original
device paths, or unrelated soundboard configuration. A selected sound/artwork becomes an independent asset descriptor.
On download, the bytes pass through `IMediaLibrary.ImportAsync` before being used.

### “My recordings” sounds

`RecordingLibrary` is a separate, intentionally permanent library of WAV/MP3/OGG sounds. Entries have a local random
ID, sanitized name, source, length and SHA-256. Soundboard import uses the same source bytes.

**Boundary:** the cloud asset is the immutable audio file and approved display name, not the index record or source.
Cross-import deduplicates by verified hash inside an account, but local sound deletion and cloud deletion remain
different operations.

## Version 1 contract

The canonical schema is `contracts/creator-library/v1/project-revision.v1.schema.json`; the C# boundary is
`StreamStudio.Core.SharedLibrary.CreatorLibraryJson`.

The wrapper identifies the editor document format and version separately from the envelope version:

- `creator-library.project-revision` envelope version `1`;
- editor `reelforge` with ReelForge project version `1`;
- an exact allowlisted Project document; and
- a strict map from ReelForge's document media ID to immutable `(assetId, assetVersion)`.

The separate `creator-library.asset` descriptor in `asset.v1.schema.json` carries kind, role, content type, length, hash
and optional media capability facts. The project revision never embeds descriptors or bytes.

Both apps compare their dependency map to ReelForge's actual `projectMediaIds` result (the C# reader performs the v1
equivalent across `main`, `overlays`, `texts`, and `audios`). A missing or extra entry is invalid. The C# reader does not
interpret or rewrite timeline items.

## Initial interoperability matrix

| Resource | Initial common format | Status |
|---|---|---|
| Final recording/clip/export | MP4 with H.264 video and AAC audio, preserved as finalized bytes | Pilot target |
| Sound | WAV, MP3, or OGG already accepted by StreamStudio | Pilot target |
| Artwork | PNG, JPEG, GIF, or WebP | Pilot target |
| ReelForge project | Allowlisted ReelForge document plus explicit byte dependencies | Requires ReelForge Slice 0 adapter |
| WebM / M4A / other browser codecs | Store as source bytes when supported; do not promise desktop editability | Capability-specific, later |
| Live/in-progress recording | Not portable | Rejected until finalized |
| Thumbnails, waveforms, speech models, fonts/cache, app settings | Rebuilt or local-only | Excluded |

The first supported real-device matrix is StreamStudio on Windows 10 2004+ and ReelForge on a current Chromium-based
Android PWA/native build. Other browsers and iOS remain supported only after the same seek, trim, audio-sync, export and
resume tests pass.

## Product and deployment decisions still open

These are recorded rather than guessed because they affect cost, legal/privacy text, or product availability:

- production identity broker and the stable cross-client subject claim;
- who owns and operates the managed service, including incident response;
- deployment region and where backups and diagnostics are retained;
- per-account bytes, transfer rate, project count, retention/trash period and monthly cost ceiling;
- Android/browser support promise and minimum OS/browser versions beyond the first pilot;
- whether export files are automatically retained or made opt-in per project.

None of these blocks a local-only Slice 0 schema and fixture. All must be resolved before the first cloud release slice.

## Evidence for Slice 0 completion

- Both repository baselines are recorded and StreamStudio's embedded pin is not confused with ReelForge `main`.
- The C# reader/writer round-trips a sanitized fixture without changing the editor document or unknown supported fields.
- The TypeScript adapter produces and reads the same fixture and proves its dependency set using ReelForge's actual
  `projectMediaIds`-style helper.
- A future envelope version and future ReelForge document version are rejected from editing.
- Device paths, active recordings, private settings, unsupported/unknown binary assets, and partial dependency closure
  fail with an explicit problem.
- Targeted C# and Node tests pass, and any real-device/cloud gate remains explicitly marked unverified.

## Slice 0 implementation record

Implemented in this worktree:

- strict C# project-revision and asset serializers/readers in `StreamStudio.Core.SharedLibrary`;
- the exact ReelForge fixture with two videos, one image and one sound, copied without byte changes;
- schema, fixture and hash documentation; and
- focused compatibility, future-version, unknown-document, dependency-closure, path, identity and optional-null tests.

StreamStudio validation:

```powershell
dotnet build tests\StreamStudio.Core.Tests\StreamStudio.Core.Tests.csproj --no-restore
dotnet test --project tests\StreamStudio.Core.Tests --no-build -- --filter-class StreamStudio.Core.Tests.SharedLibrary.CreatorLibraryContractTests
dotnet test --project tests\StreamStudio.Core.Tests --no-build
```

The focused contract class passes 10/10. The full Core run passes 5,001 tests with one dedicated external-container test
skipped. Both JSON schemas validate as Draft 2020-12 and accept the pinned fixtures; the Asset schema rejects a MIME
prefix that disagrees with its kind.

ReelForge's companion workstream produced the same project fixture and schemas from current factories. Its final
schema-focused Node suite passed 8/8, its broader contract/backup compatibility run passed 46/46, and no runtime,
authentication, package or storage behavior changed there.

**Still unverified by Slice 0:** real federated sign-in, cross-identity isolation, Azure transfer grants, cost/quota
limits, app backgrounding, a real Android/Windows round trip, and codec behavior on each target device. Those remain
release gates for later slices and were not simulated as completed.
