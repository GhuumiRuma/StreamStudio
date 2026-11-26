using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Security;

public static class MaskingRegistration
{
    /// <summary>Registers the secret masker as <see cref="ISecretMasker"/> and <see cref="ISecretRegistry"/> (one shared instance).</summary>
    public static IServiceCollection AddStreamStudioMasking(this IServiceCollection services)
    {
        services.AddSingleton<SecretMasker>();
        services.AddSingletonAs<SecretMasker, ISecretMasker, ISecretRegistry>();
        return services;
    }
}
