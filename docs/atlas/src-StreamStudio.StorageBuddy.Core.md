# src/StreamStudio.StorageBuddy.Core

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.StorageBuddy.Core

| File | How to read it |
|---|---|
| [AzureBlobStorageBrowser.cs](../../src/StreamStudio.StorageBuddy.Core/AzureBlobStorageBrowser.cs) | Declares AzureBlobStorageBrowser. Methods to explore: ListAsync, ExistsAsync, UploadAsync. |
| [BlobPath.cs](../../src/StreamStudio.StorageBuddy.Core/BlobPath.cs) | Declares BlobPath. Methods to explore: NormalizePrefix, Combine, PrefixOf. |
| [IStorageBrowser.cs](../../src/StreamStudio.StorageBuddy.Core/IStorageBrowser.cs) | Declares IStorageBrowser. |
| [StorageConnection.cs](../../src/StreamStudio.StorageBuddy.Core/StorageConnection.cs) | Declares StorageConnection. Methods to explore: Problem, Normalize, ContainerPattern. |
| [StorageModels.cs](../../src/StreamStudio.StorageBuddy.Core/StorageModels.cs) | Declares StorageEntry, StorageTransferProgress, StorageProblem, StorageBuddyException. |
| [StreamStudio.StorageBuddy.Core.csproj](../../src/StreamStudio.StorageBuddy.Core/StreamStudio.StorageBuddy.Core.csproj) | Build definition for StreamStudio.StorageBuddy.Core. |

## src/StreamStudio.StorageBuddy.Core/Properties

| File | How to read it |
|---|---|
| [AssemblyInfo.cs](../../src/StreamStudio.StorageBuddy.Core/Properties/AssemblyInfo.cs) | using System.Runtime.CompilerServices; |
