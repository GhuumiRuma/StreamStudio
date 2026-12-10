# src/StreamStudio.CloudLibrary.Contracts

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.CloudLibrary.Contracts

| File | How to read it |
|---|---|
| [CloudFileFormats.cs](../../src/StreamStudio.CloudLibrary.Contracts/CloudFileFormats.cs) | The few file types StreamStudio uploads, so those copies open on any device: video is MP4, sound is MP3, and pictures are PNG, JPEG or GIF. The app converts other files before sending, and the service refuses anything else. Declares CloudFileFormats. |
| [CloudLibraryRules.cs](../../src/StreamStudio.CloudLibrary.Contracts/CloudLibraryRules.cs) | The limits and checks both sides apply, so a bad request is refused before any byte moves. Declares CloudLibraryRules. |
| [CloudLibraryWire.cs](../../src/StreamStudio.CloudLibrary.Contracts/CloudLibraryWire.cs) | The kind of file in the library. File is reserved for view-only entries from other apps. Declares CloudAssetKind, CloudAssetRole, CloudAssetState, StartUploadRequest, TransferGrant, CloudAsset, StartUploadResponse, CloudLibraryListing, CloudLibraryConnection, CloudProblem, CloudProblemKind, CloudLibraryJson, CloudLibraryCapabilities. |
| [StreamStudio.CloudLibrary.Contracts.csproj](../../src/StreamStudio.CloudLibrary.Contracts/StreamStudio.CloudLibrary.Contracts.csproj) | Build definition for StreamStudio.CloudLibrary.Contracts. |
