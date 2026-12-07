# src/StreamStudio.StorageBuddy.App

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.StorageBuddy.App

| File | How to read it |
|---|---|
| [App.xaml](../../src/StreamStudio.StorageBuddy.App/App.xaml) | WPF Application for App; defines native resources or visual structure. |
| [App.xaml.cs](../../src/StreamStudio.StorageBuddy.App/App.xaml.cs) | Declares App. |
| [FormatHelpers.cs](../../src/StreamStudio.StorageBuddy.App/FormatHelpers.cs) | Declares FormatHelpers. Methods to explore: FormatSize, FormatModified, Kind. |
| [MainPage.xaml](../../src/StreamStudio.StorageBuddy.App/MainPage.xaml) | WPF ContentPage for MainPage; defines native resources or visual structure. |
| [MainPage.xaml.cs](../../src/StreamStudio.StorageBuddy.App/MainPage.xaml.cs) | Declares MainPage. |
| [MauiProgram.cs](../../src/StreamStudio.StorageBuddy.App/MauiProgram.cs) | Declares MauiProgram. |
| [StreamStudio.StorageBuddy.App.csproj](../../src/StreamStudio.StorageBuddy.App/StreamStudio.StorageBuddy.App.csproj) | Build definition for StreamStudio.StorageBuddy.App. References: StreamStudio.StorageBuddy.Core.csproj. |

## src/StreamStudio.StorageBuddy.App/Components/Layout

| File | How to read it |
|---|---|
| [MainLayout.razor](../../src/StreamStudio.StorageBuddy.App/Components/Layout/MainLayout.razor) | Blazor component or shared Razor directives. |

## src/StreamStudio.StorageBuddy.App/Components/Pages

| File | How to read it |
|---|---|
| [Home.razor](../../src/StreamStudio.StorageBuddy.App/Components/Pages/Home.razor) | Page at /. |
| [NotFound.razor](../../src/StreamStudio.StorageBuddy.App/Components/Pages/NotFound.razor) | Page at /not-found. |
| [Settings.razor](../../src/StreamStudio.StorageBuddy.App/Components/Pages/Settings.razor) | Page at /settings. |
| [Transfers.razor](../../src/StreamStudio.StorageBuddy.App/Components/Pages/Transfers.razor) | Page at /transfers. |

## src/StreamStudio.StorageBuddy.App/Components

| File | How to read it |
|---|---|
| [Routes.razor](../../src/StreamStudio.StorageBuddy.App/Components/Routes.razor) | Blazor component or shared Razor directives. |
| [SessionComponent.cs](../../src/StreamStudio.StorageBuddy.App/Components/SessionComponent.cs) | Declares SessionComponent. Methods to explore: OnInitializedAsync, Dispose, OnSessionChanged. |
| [_Imports.razor](../../src/StreamStudio.StorageBuddy.App/Components/_Imports.razor) | Blazor component or shared Razor directives. |

## src/StreamStudio.StorageBuddy.App/Components/Shared

| File | How to read it |
|---|---|
| [AppIcon.razor](../../src/StreamStudio.StorageBuddy.App/Components/Shared/AppIcon.razor) | Blazor component or shared Razor directives. |
| [ConnectionEditor.razor](../../src/StreamStudio.StorageBuddy.App/Components/Shared/ConnectionEditor.razor) | Blazor component or shared Razor directives. |

## src/StreamStudio.StorageBuddy.App/Platforms/Android

| File | How to read it |
|---|---|
| [AndroidManifest.xml](../../src/StreamStudio.StorageBuddy.App/Platforms/Android/AndroidManifest.xml) | See AndroidManifest.xml in src/StreamStudio.StorageBuddy.App/Platforms/Android. |
| [MainActivity.cs](../../src/StreamStudio.StorageBuddy.App/Platforms/Android/MainActivity.cs) | Declares MainActivity. Methods to explore: OnActivityResult. |
| [MainApplication.cs](../../src/StreamStudio.StorageBuddy.App/Platforms/Android/MainApplication.cs) | Declares MainApplication. |
| [StorageBuddyBrowserTabActivity.cs](../../src/StreamStudio.StorageBuddy.App/Platforms/Android/StorageBuddyBrowserTabActivity.cs) | Declares StorageBuddyBrowserTabActivity. |

## src/StreamStudio.StorageBuddy.App/Platforms/Android/Resources/values

| File | How to read it |
|---|---|
| [colors.xml](../../src/StreamStudio.StorageBuddy.App/Platforms/Android/Resources/values/colors.xml) | See colors.xml in src/StreamStudio.StorageBuddy.App/Platforms/Android/Resources/values. |

## src/StreamStudio.StorageBuddy.App/Platforms/Windows

| File | How to read it |
|---|---|
| [App.xaml](../../src/StreamStudio.StorageBuddy.App/Platforms/Windows/App.xaml) | WPF maui for App; defines native resources or visual structure. |
| [App.xaml.cs](../../src/StreamStudio.StorageBuddy.App/Platforms/Windows/App.xaml.cs) | Declares App. |
| [Package.appxmanifest](../../src/StreamStudio.StorageBuddy.App/Platforms/Windows/Package.appxmanifest) | See Package.appxmanifest in src/StreamStudio.StorageBuddy.App/Platforms/Windows. |
| [app.manifest](../../src/StreamStudio.StorageBuddy.App/Platforms/Windows/app.manifest) | Windows process manifest; read alongside the owning project file. |

## src/StreamStudio.StorageBuddy.App/Properties

| File | How to read it |
|---|---|
| [launchSettings.json](../../src/StreamStudio.StorageBuddy.App/Properties/launchSettings.json) | Local launch profile for the webhook project. |

## src/StreamStudio.StorageBuddy.App/Resources/AppIcon

| File | How to read it |
|---|---|
| [appicon.svg](../../src/StreamStudio.StorageBuddy.App/Resources/AppIcon/appicon.svg) | See appicon.svg in src/StreamStudio.StorageBuddy.App/Resources/AppIcon. |
| [appiconfg.svg](../../src/StreamStudio.StorageBuddy.App/Resources/AppIcon/appiconfg.svg) | See appiconfg.svg in src/StreamStudio.StorageBuddy.App/Resources/AppIcon. |

## src/StreamStudio.StorageBuddy.App/Resources/Splash

| File | How to read it |
|---|---|
| [splash.svg](../../src/StreamStudio.StorageBuddy.App/Resources/Splash/splash.svg) | See splash.svg in src/StreamStudio.StorageBuddy.App/Resources/Splash. |

## src/StreamStudio.StorageBuddy.App/Services

| File | How to read it |
|---|---|
| [MauiFileTransferService.cs](../../src/StreamStudio.StorageBuddy.App/Services/MauiFileTransferService.cs) | Declares StorageUploadFile, IFileTransferService, MauiFileTransferService. Methods to explore: PickUploadsAsync, SaveDownloadAsync. |
| [MsalStorageSignIn.cs](../../src/StreamStudio.StorageBuddy.App/Services/MsalStorageSignIn.cs) | Declares MsalStorageSignIn. Methods to explore: TrySignInQuietlyAsync, SignInAsync, SignOutAsync. |
| [StorageBuddySession.cs](../../src/StreamStudio.StorageBuddy.App/Services/StorageBuddySession.cs) | Declares StorageTransferState, StorageTransferDirection, StorageTransfer, StorageBuddySession. Methods to explore: InitializeAsync, ConnectAsync, SignInAsync. |
| [StorageConnectionStore.cs](../../src/StreamStudio.StorageBuddy.App/Services/StorageConnectionStore.cs) | Declares StorageConnectionStore. Methods to explore: LoadAsync, SaveAsync, Clear. |

## src/StreamStudio.StorageBuddy.App/wwwroot

| File | How to read it |
|---|---|
| [app.css](../../src/StreamStudio.StorageBuddy.App/wwwroot/app.css) | Shared styles loaded by the desktop HTML host, alongside scoped component styles. |
| [index.html](../../src/StreamStudio.StorageBuddy.App/wwwroot/index.html) | HTML host page for the desktop Blazor UI. |
