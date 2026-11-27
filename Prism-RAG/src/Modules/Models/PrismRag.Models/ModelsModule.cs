using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Endpoints;
using PrismRag.Models.Infrastructure;

namespace PrismRag.Models;

/// <summary>
/// The Models module as a host sees it: the provider catalogue, the workspaces' provider instances and their models,
/// the default models (WP-2.1), and the model resolver with its client cache (WP-2.2). The API host registers it; its
/// routes are mapped with every module's.
/// </summary>
public static class ModelsModule
{
    /// <summary>
    /// Registers the module: its context, the catalogue of the installed model-provider plugins, the discovery cache and
    /// connection checks, the handlers, the operator's platform defaults (<c>PrismRag:Models</c>), the model resolver
    /// (<see cref="Contracts.IModelResolver"/>) and its client cache, and the routes.
    /// </summary>
    public static IServiceCollection AddModelsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ModelsDbContext>();
        services.AddOptions<ModelsOptions>().Bind(configuration.GetSection(ModelsOptions.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ModelsOptions>, ModelsOptionsValidator>();
        services.AddSingleton<ProviderCatalogue>();
        services.AddSingleton<ModelDiscovery>();
        services.AddSingleton<ConnectionChecker>();
        services.AddScoped<DefaultModelsService>();
        services.AddSingleton<ModelClientCache>();
        services.AddScoped<IModelResolver, ModelResolver>();
        services.AddSingleton<IIntegrationEventMapper, ModelsEventMapper>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(ModelsModule).Assembly);
        services.AddIntegrationEventHandler<WorkspaceCreated, PlatformDefaultModelsSeeder, ModelsDbContext>(PlatformDefaultModelsSeeder.Consumer);
        services.AddIntegrationEventHandler<ProviderInstanceChanged, ModelClientCacheInvalidator, ModelsDbContext>(ModelClientCacheInvalidator.Consumer);
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<ModelsEndpointModule>();
        return services;
    }
}
