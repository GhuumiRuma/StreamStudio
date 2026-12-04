# src/StreamStudio.CloudLibrary.Contracts

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.CloudLibrary.Contracts

| File | How to read it |
|---|---|
| [CloudLibraryRules.cs](../../src/StreamStudio.CloudLibrary.Contracts/CloudLibraryRules.cs) | The limits and checks both sides apply, so a bad request is refused before any byte moves. Declares CloudLibraryRules. |
| [CloudLibraryWire.cs](../../src/StreamStudio.CloudLibrary.Contracts/CloudLibraryWire.cs) | The kind of file in the library. The names match the creator-library asset schema. Declares CloudAssetKind, CloudAssetRole, CloudAssetState, StartUploadRequest, TransferGrant, CloudAsset, StartUploadResponse, CloudLibraryListing, CloudProblem, CloudProblemKind, CloudLibraryJson. |
| [StreamStudio.CloudLibrary.Contracts.csproj](../../src/StreamStudio.CloudLibrary.Contracts/StreamStudio.CloudLibrary.Contracts.csproj) | Build definition for StreamStudio.CloudLibrary.Contracts. |
