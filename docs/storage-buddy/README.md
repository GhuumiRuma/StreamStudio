# StorageBuddy

StorageBuddy is a standalone file explorer for one Azure Blob container. The shared .NET MAUI Blazor
Hybrid app runs on 64-bit Windows and Android, and it is independent of Stream Studio and ReelForge.
It does not call the Stream Studio cloud-library broker, scan local creator folders, or perform
background synchronization.

## Supported operations

- Browse hierarchical virtual folders in the configured container.
- Upload one or more files chosen with the operating-system file picker.
- Download a file to a location chosen with the operating-system save dialog.
- Create an empty folder.
- Rename a file or folder.
- Delete a file or a folder and its contents after explicit confirmation.
- Search the current folder and track upload/download progress.

Azure Blob Storage does not contain real folders. StorageBuddy shows `/`-separated prefixes as folders
and writes a hidden `.storagebuddy-folder` marker for folders that have no children. Renaming a
folder performs a conflict-checked copy for every contained blob, then deletes the originals after all
copies finish. A failed copy keeps the originals; a failed final delete reports the problem and leaves
the copied files rather than risking data loss. There is no recycle bin in Blob Storage, so deletion is
permanent unless the storage account has its own versioning or retention policy.

## One-time Azure setup

StorageBuddy uses Microsoft sign-in with `https://storage.azure.com/.default` and never accepts an
account key or connection string.

1. **Register a public-client app in Microsoft Entra ID.**
   - Use a single-tenant or multitenant registration that includes the people who may use the container.
   - Add the delegated permission **Azure Storage > user_impersonation**.
   - Enable **Allow public client flows**.
   - Add `http://localhost` under Mobile and desktop applications for Windows.
   - Add the custom redirect URI `storagebuddy://auth` for Android.
2. **Grant container data access.** Assign the signed-in identity **Storage Blob Data Contributor** at
   the container scope. Use a narrower role only if you intentionally want to prevent one of the
   explorer operations.
3. **Copy four public setup values** from Azure:
   - Blob service endpoint, for example `https://youraccount.blob.core.windows.net`;
   - container name;
   - directory (tenant) ID; and
   - application (client) ID.
4. Open StorageBuddy, enter those values, and choose **Connect with Microsoft**.

The Azure administrator must register the Android redirect for this exact app. The Android package ID
is `com.ghuumiruma.storagebuddy`. A different signing identity or app registration still uses the same
public-client redirect, so validate both the registration and installed package during a release.

## Privacy and security

- The app has no account key, client secret, broker, analytics, or automatic file scan.
- Microsoft receives the interactive sign-in. Azure receives the direct Blob requests and file bytes
  for operations you initiate.
- The connection IDs and address, plus the MSAL token cache, are held in the operating system's secure
  application storage.
- **Sign out** removes cached Microsoft accounts. **Remove connection** also removes the saved
  connection details from that device.
- Downloads are staged in the app cache, passed to the operating-system save dialog, and removed from
  the cache afterward.
- Existing files are never overwritten by upload or rename. A name conflict is reported before the
  operation.

For account security, assign data-plane permissions at the container scope, keep the Microsoft app
registration public-client only (no secret), and use the storage account's own versioning, soft-delete,
and network controls if those are required.

## Build

The repository pins .NET 10 and the platform workloads:

```powershell
dotnet workload restore src\StreamStudio.StorageBuddy.App\StreamStudio.StorageBuddy.App.csproj
dotnet build src\StreamStudio.StorageBuddy.App\StreamStudio.StorageBuddy.App.csproj -f net10.0-windows10.0.19041.0 -c Release
dotnet build src\StreamStudio.StorageBuddy.App\StreamStudio.StorageBuddy.App.csproj -f net10.0-android -c Release
```

Publish an unpackaged Windows build or an Android package:

```powershell
dotnet publish src\StreamStudio.StorageBuddy.App\StreamStudio.StorageBuddy.App.csproj -f net10.0-windows10.0.19041.0 -c Release -r win-x64 -p:WindowsPackageType=None -o artifacts\StorageBuddy\windows
dotnet publish src\StreamStudio.StorageBuddy.App\StreamStudio.StorageBuddy.App.csproj -f net10.0-android -c Release -r android-arm64 -p:AndroidPackageFormat=apk -o artifacts\StorageBuddy\android
```

The Android release package must be signed with the organization's keystore before distribution. The
command above proves the package builds; it does not invent or store a signing key.

## Architecture

```mermaid
flowchart LR
    UI["Shared StorageBuddy Blazor UI"] --> Session["MAUI session and transfer state"]
    Session --> MSAL["Microsoft public-client sign-in"]
    Session --> Picker["Windows/Android file and save pickers"]
    Session --> Core["StorageBuddy Core"]
    Core --> Blob["Direct Azure Blob Storage requests"]
    MSAL --> Login["Microsoft identity platform"]
    Core -. file and folder bytes .-> Blob
```

`StreamStudio.StorageBuddy.Core` is platform-neutral and owns connection/path validation and all Blob
operations. `StreamStudio.StorageBuddy.App` owns native authentication, secure storage, native file
dialogs, MAUI startup, and the responsive explorer UI.

## Tests

```powershell
dotnet test --project tests\StreamStudio.StorageBuddy.Tests -- --filter-namespace StreamStudio.StorageBuddy.Tests
```

The focused suite covers connection validation, safe virtual paths, reserved folder markers, and
path-bending edge cases. Real sign-in and Azure round-trip checks require your registered app, a test
container, Windows, and an Android device; repository tests do not contain cloud credentials.
