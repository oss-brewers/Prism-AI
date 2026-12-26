using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace PrismRag.Templates;

/// <summary>
/// The Templates module as a host sees it (design/Prism-RAG, design 04; work packages C1.7 and C4): the template engine,
/// and, as later packages add them, the template store, the skill library, the function catalogue and their routes.
/// </summary>
public static class TemplatesModule
{
    /// <summary>Registers the module.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The host's configuration.</param>
    public static IServiceCollection AddTemplatesModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        return services;
    }
}
