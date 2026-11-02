using Microsoft.Extensions.DependencyInjection;

namespace StreamStudio.Core.Security;

public static class MaskingRegistration
{
    /// <summary>Registers the secret masker as <see cref="ISecretMasker"/> and <see cref="ISecretRegistry"/> (one shared instance).</summary>
    public static IServiceCollection AddStreamStudioMasking(this IServiceCollection services)
    {
        services.AddSingleton<SecretMasker>();
        services.AddSingleton<ISecretMasker>(static sp => sp.GetRequiredService<SecretMasker>());
        services.AddSingleton<ISecretRegistry>(static sp => sp.GetRequiredService<SecretMasker>());
        return services;
    }
}
