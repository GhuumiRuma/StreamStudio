# tests/StreamStudio.StorageBuddy.Tests

[All projects](README.md) · [Reading guide](../repository-guide.md)

## tests/StreamStudio.StorageBuddy.Tests

| File | How to read it |
|---|---|
| [AzureBlobStorageBrowserTests.cs](../../tests/StreamStudio.StorageBuddy.Tests/AzureBlobStorageBrowserTests.cs) | Declares AzureBlobStorageBrowserTests. Methods to explore: Rename\_uses\_the\_same\_source\_etag\_for\_copy\_and\_delete, Rename\_reports\_a\_conflict\_when\_the\_source\_changes\_after\_copy, Folder\_rename\_uses\_each\_source\_etag\_when\_deleting\_originals. |
| [BlobPathTests.cs](../../tests/StreamStudio.StorageBuddy.Tests/BlobPathTests.cs) | Declares BlobPathTests. Methods to explore: Combines\_and\_normalizes\_a\_folder\_path, The\_root\_has\_no\_prefix, Preserves\_spaces\_that\_are\_part\_of\_an\_existing\_blob\_path. |
| [StorageConnectionTests.cs](../../tests/StreamStudio.StorageBuddy.Tests/StorageConnectionTests.cs) | Declares StorageConnectionTests. Methods to explore: Normalizes\_a\_complete\_storage\_connection, Rejects\_invalid\_blob\_container\_names, Rejects\_addresses\_that\_are\_not\_plain\_blob\_endpoints. |
| [StreamStudio.StorageBuddy.Tests.csproj](../../tests/StreamStudio.StorageBuddy.Tests/StreamStudio.StorageBuddy.Tests.csproj) | Build definition for StreamStudio.StorageBuddy.Tests. References: StreamStudio.StorageBuddy.Core.csproj. |
