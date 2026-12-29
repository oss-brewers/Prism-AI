using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Canvas.Nodes;

namespace Prism.Studio.Planes.Context;

/// <summary>Registers the context plane (T10.1), in place of <see cref="NullContextPlane"/>. The host finds this package by name and calls
/// <see cref="AddPrismStudioContextPlane"/> only when the deployment enables the plane: a host built without it carries nothing of it, and one built
/// with it (<c>-p:PrismStudioContext=true</c>) loads nothing of it while the plane is off.</summary>
public static class ContextPlaneServiceCollectionExtensions
{
    /// <summary>Adds the context plane with the settings of <c>Prism:Studio:Planes:Context</c>. The host supplies the bindings' source, the service
    /// tokens, and, where it has them, an <see cref="Infrastructure.Security.IWorkspaceSecretReader"/> for credentials and the embedded Prism-RAG
    /// (<see cref="IEmbeddedContextHost"/>) for in-process bindings.</summary>
    public static IServiceCollection AddPrismStudioContextPlane(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new ContextPlaneOptions();
        configuration.GetSection(ContextPlaneOptions.Section).Bind(options);
        foreach (var endpoint in configuration.GetSection(ContextPlaneOptions.Section + ":AllowedEndpoints").Get<string[]>() ?? [])
        {
            if (!options.AllowedEndpoints.Contains(endpoint))
            {
                options.AllowedEndpoints.Add(endpoint);
            }
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options);
        services.TryAddSingleton<ContextHttpHandler>();
        services.TryAddSingleton<ContextTransport>();
        services.TryAddSingleton<ContextPlane>();
        services.Replace(ServiceDescriptor.Singleton<IContextPlane>(sp => sp.GetRequiredService<ContextPlane>()));

        // The context canvas's node types from the bound Prism-RAG's catalogue (T10.2), over the deployment's own catalogue, whichever of the two
        // registrations comes first: the Catalogue module adds its provider only where none is registered.
        services.TryAddSingleton<NodeCatalogueProvider>();
        services.Replace(ServiceDescriptor.Singleton<INodeCatalogueProvider>(sp =>
            new ContextNodeCatalogueProvider(sp.GetRequiredService<NodeCatalogueProvider>(), sp.GetRequiredService<IContextPlane>())));
        return services;
    }
}
