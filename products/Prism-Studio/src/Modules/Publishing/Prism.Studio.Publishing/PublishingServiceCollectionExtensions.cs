using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Planes;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Publishing.Resolution;

namespace Prism.Studio.Publishing;

/// <summary>Registers the Publishing module: the resolver (T6.4) and the publication (T6.5); releases and test publications arrive with T6.6.</summary>
public static class PublishingServiceCollectionExtensions
{
    /// <summary>Adds the module's services.</summary>
    public static IServiceCollection AddPrismStudioPublishing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<ReferenceResolver>();
        // Pass 7 for a context layer (T10.2), over the context plane where the deployment has one, with the context compiler (T10.3); the Design
        // module asks it at a draft's validation.
        services.TryAddSingleton(sp => new ContextPassSeven(sp.GetService<IContextPlane>() ?? NullContextPlane.Instance,
            sp.GetService<IContextTemplateCompiler>() ?? new ContextCompiler()));
        services.TryAddSingleton<IContextLayerCheck>(sp => sp.GetRequiredService<ContextPassSeven>());
        services.TryAddScoped<Publisher>();
        services.TryAddScoped<ContextActivation>();
        services.TryAddScoped<IDraftTests, Publication.DraftTests>();
        services.TryAddScoped<SecondApproval>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPendingChanges, SecondApproval>());
        services.AddEndpointModule<PublishEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IRetentionParticipant, Publication.VersionRetention>());
        return services;
    }
}
