using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Presentation.CloudLibrary;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Obs;
using StreamStudio.Core.Presentation.Settings;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Presentation;

/// <summary>
/// Registers the page models. A model is transient, one per component, and is disposed with it (a component that
/// derives from <c>OwningComponentBase&lt;TModel&gt;</c> owns it); what must outlive a component lives in a singleton.
/// </summary>
public static class PresentationRegistration
{
    public static IServiceCollection AddStreamStudioPresentation(this IServiceCollection services)
    {
        services.AddSingleton<ITwitchFixOffer, TwitchFixOffer>();
        services.AddTransient<TwitchFixModel>();
        services.AddTransient<CloudFilesModel>();
        services.AddTransient<GoLiveModel>();
        services.AddTransient<SettingsPageModel>();
        services.AddTransient<ArrangeToolsModel>();
        services.AddTransient<AddSourceModel>();
        services.AddTransient<SourceSettingsModel>();
        services.AddTransient<HeadphonesPickerModel>();
        services.AddSingleton<FaceLookEditorModelFactory>();
        return services;
    }
}
