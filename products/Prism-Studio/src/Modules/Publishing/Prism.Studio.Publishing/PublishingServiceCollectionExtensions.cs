using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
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
        services.TryAddScoped<Publisher>();
        services.TryAddScoped<IDraftTests, Publication.DraftTests>();
        services.TryAddScoped<SecondApproval>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPendingChanges, SecondApproval>());
        services.AddEndpointModule<PublishEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IRetentionParticipant, Publication.VersionRetention>());
        return services;
    }
}
