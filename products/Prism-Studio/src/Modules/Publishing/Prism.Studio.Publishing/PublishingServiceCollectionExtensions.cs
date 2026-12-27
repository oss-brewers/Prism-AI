using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Publishing.Resolution;

namespace Prism.Studio.Publishing;

/// <summary>Registers the Publishing module: the resolver (T6.4); the publication, releases and test publications arrive with T6.5 and T6.6.</summary>
public static class PublishingServiceCollectionExtensions
{
    /// <summary>Adds the module's services.</summary>
    public static IServiceCollection AddPrismStudioPublishing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<ReferenceResolver>();
        return services;
    }
}
