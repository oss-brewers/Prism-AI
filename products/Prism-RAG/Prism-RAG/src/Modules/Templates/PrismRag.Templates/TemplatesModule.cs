using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Templates.Application;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Endpoints;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates;

/// <summary>
/// The Templates module as a host sees it (design/Prism-RAG, design 04; work packages C1.7 and C4): the template engine,
/// the template store and its routes (C4.2), and, as later packages add them, the validator, the skill library and the
/// function catalogue.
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
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<TemplatesDbContext>();
        services.AddPrismRagEndpointSecurity();
        services.TryAddSingleton<ResolvedTemplateCache>();
        services.AddScoped<TemplateService>();
        services.AddScoped<ITemplateResolver>(provider => provider.GetRequiredService<TemplateService>());
        services.AddSingleton<IIntegrationEventMapper, TemplatesEventMapper>();
        services.AddEndpointModule<TemplateEndpointModule>();
        return services;
    }
}
