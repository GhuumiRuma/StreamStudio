# Creator library contract

This directory is the first cross-app boundary for StreamStudio and ReelForge. It is intentionally independent of
authentication, Azure, an HTTP transport, and either app's local database.

## Version 1 scope

`v1/project-revision.v1.schema.json` describes one portable ReelForge project revision. The revision contains:

- an editor-readable project document;
- an explicit mapping from the editor's media IDs to immutable `(assetId, assetVersion)` library references; and
- an optional base revision used by the service for conflict detection.

`v1/asset.v1.schema.json` describes the separate metadata record for one immutable finalized asset. Asset bytes are
never embedded in either JSON manifest.

The manifest never contains a local path, access token, workspace credential, StreamStudio setting, or ReelForge
device preference. It can contain an editor document with user-authored captions and names, so it must be treated as
private project content.

Unknown members inside the supported editor `document` are preserved. Envelope, editor, asset and dependency-reference
members are strict so misspellings cannot silently turn into a different upload. A reader must reject an unsupported
envelope, editor or document version before attempting to edit it. A newer client may save unknown document members
only when its writer explicitly supports that operation.

## Ownership and evolution

The JSON schema and its checked-in examples are the wire-language authority for Slice 0. StreamStudio's
`CreatorLibraryJson` and ReelForge's TypeScript reader/writer must both pass the same example. A semantic or required
field change needs a version bump and matching compatibility fixtures in both repositories.

The checked-in ReelForge fixture is `v1/project-revision.v1.fixture.json`; its SHA-256 is
`f723f3d3433e75b50e8b17ecb0b917abe49bdb99bb234e38751098cba95df0c7`. It is reconstructed by ReelForge's current
factories and closes exactly over two videos, one image, and one sound.
The project and asset schema SHA-256 values are
`4612334c35ff9b52508dd65d83730c32ed9a1445eedf059bf07f307426132c4b` and
`715108cfbb4a7df87754ab90a361584d7307ea4f6a113e99d266d8a5cf5fb9bc`, respectively. Until a separate contract package
owns distribution, keep these bytes and the ReelForge copies identical.

The C# model deliberately keeps the editor document as `JsonElement`. ReelForge owns the document's exact allowlist
and dependency enumeration; StreamStudio validates the envelope and transports it without partially understanding a
timeline.

## Invariants

1. An `(assetId, assetVersion)` refers to immutable finalized bytes. Editing bytes creates a new version (or asset);
   metadata is not inferred from its display name.
2. Every project dependency has one catalog asset reference, and the dependency map exactly matches the document's
   required media IDs.
3. A project is publishable only after every dependency asset has been finalized and hash-verified.
4. No client uses a file name as a path. The device maps the asset ID to a cache path after import validation.
5. The local version is the durable copy. Nothing in this contract permits capture, autosave, or export to depend on a
   network response.
6. Thumbnails, waveforms, fonts/model downloads, local caches, and generated editor databases are not portable
   dependencies.

Transport, identity, quotas, signed transfer grants, change cursors, and backing-storage selection are separate
contracts and are intentionally absent from Slice 0.
