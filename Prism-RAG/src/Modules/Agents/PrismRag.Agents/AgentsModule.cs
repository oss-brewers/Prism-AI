using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Agents.Application;
using PrismRag.Agents.Endpoints;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Agents;

/// <summary>
/// The Agents module as a host sees it: agents, their drafts, versions, templates and the catalogues (WP-6.3). The API
/// host registers its routes; the worker finds the canvas of an agent run through it.
/// </summary>
public static class AgentsModule
{
    /// <summary>
    /// Registers the module: its context, the handlers, the resolver of an agent for the permission filter, the resource
    /// checks of the checklist, the run services with the agents as the definitions of agent runs, and the routes.
    /// </summary>
    public static IServiceCollection AddAgentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<AgentsDbContext>();
        services.AddPrismRagRuns(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunDefinitionSource, AgentDefinitionSource>());
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(AgentsModule).Assembly);
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, AgentRefResolver>();
        services.TryAddScoped<CanvasResourceChecker>();
        services.TryAddScoped<ICanvasResourceChecker>(provider => provider.GetRequiredService<CanvasResourceChecker>());
        services.AddEndpointModule<AgentsEndpointModule>();
        return services;
    }
}
