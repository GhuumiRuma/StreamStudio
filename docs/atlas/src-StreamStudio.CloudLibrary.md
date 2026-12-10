# src/StreamStudio.CloudLibrary

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.CloudLibrary

| File | How to read it |
|---|---|
| [BlobLibraryCatalog.cs](../../src/StreamStudio.CloudLibrary/BlobLibraryCatalog.cs) | Declares BlobLibraryCatalog. Methods to explore: ReadAsync, ReadOnlyBlobNameAsync, UpdateAsync. |
| [BlobObjectStore.cs](../../src/StreamStudio.CloudLibrary/BlobObjectStore.cs) | Writes and reads the private container with the Function's own managed identity. The only thing that leaves is a signed address for one object that lasts an hour and is good for one job. Declares BlobObjectStore. |
| [ConnectionFunctions.cs](../../src/StreamStudio.CloudLibrary/ConnectionFunctions.cs) | Tells an app that has only the library address which Microsoft sign-in to use. Anyone may ask: the IDs aren't secret, and every library call still needs the owner's own sign-in. Declares ConnectionFunctions. |
| [LibraryException.cs](../../src/StreamStudio.CloudLibrary/LibraryException.cs) | A refusal the caller can be told about, in plain words. It never carries a token, a signed address or a path. Declares LibraryException. |
| [LibraryFunctions.cs](../../src/StreamStudio.CloudLibrary/LibraryFunctions.cs) | Declares LibraryFunctions. Methods to explore: ListAsync, StartAsync, RegrantAsync. |
| [LibraryService.cs](../../src/StreamStudio.CloudLibrary/LibraryService.cs) | What the library does, apart from HTTP and Azure, so the rules can be tested alone. Only the signed-in owner reaches it: the caller has already been checked. Declares LibraryService. |
| [OwnerAuthenticator.cs](../../src/StreamStudio.CloudLibrary/OwnerAuthenticator.cs) | Lets only one person in: the owner, signed in with Microsoft Entra to this app, asking for this API's own permission. Anything else is refused before the library is touched. Declares OwnerAuthenticator. |
| [Ports.cs](../../src/StreamStudio.CloudLibrary/Ports.cs) | The list of everything in the library, including discovered read-only files. StreamStudio's entries are saved in one document with a compare-and-swap, so two calls at once can't both spend the same space. Declares ILibraryCatalog, IObjectStore. |
| [Program.cs](../../src/StreamStudio.CloudLibrary/Program.cs) | Starts the Azure Functions host and registers its services. Declares StorageClients. |
| [StreamStudio.CloudLibrary.csproj](../../src/StreamStudio.CloudLibrary/StreamStudio.CloudLibrary.csproj) | Build definition for StreamStudio.CloudLibrary. References: StreamStudio.CloudLibrary.Contracts.csproj. |
| [host.json](../../src/StreamStudio.CloudLibrary/host.json) | Runtime configuration for the Azure Functions host. |
