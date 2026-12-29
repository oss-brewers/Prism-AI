using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway.Hosting;
using Prism.Studio.Runtime.Secrets;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Host;

/// <summary>Puts Studio's secret provider in front of the one the host registered (T4.7).</summary>
internal static class StudioSecrets
{
    /// <summary>Replaces the registered <see cref="ISecretProvider"/> with Studio's, which falls back to it.</summary>
    public static void PutInFront(IServiceCollection services)
    {
        var original = services.LastOrDefault(d => d.ServiceType == typeof(ISecretProvider));
        services.RemoveAll<ISecretProvider>();
        services.AddSingleton<ISecretProvider>(sp => new StudioSecretProvider(sp.GetRequiredService<ProtectedSecretStore>(), original is null ? null : Create(sp, original)));
    }

    private static ISecretProvider Create(IServiceProvider services, ServiceDescriptor descriptor) => descriptor switch
    {
        { ImplementationInstance: ISecretProvider instance } => instance,
        { ImplementationFactory: { } factory } => (ISecretProvider)factory(services),
        { ImplementationType: { } type } => (ISecretProvider)ActivatorUtilities.CreateInstance(services, type),
        _ => throw new InvalidOperationException("The host's secret provider cannot be created."),
    };
}
