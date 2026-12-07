using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;

namespace StreamStudio.StorageBuddy.App;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseMauiCommunityToolkit();

		builder.Services.AddMauiBlazorWebView();
		builder.Services.AddSingleton<StorageConnectionStore>();
		builder.Services.AddSingleton<MsalStorageSignIn>();
		builder.Services.AddSingleton<IFileTransferService, MauiFileTransferService>();
		builder.Services.AddSingleton<StorageBuddySession>();

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
