using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Operations;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Text;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Endpoints;
using PrismRag.Models.Gateway;
using PrismRag.Models.Infrastructure;

namespace PrismRag.Models;

/// <summary>
/// The Models module as a host sees it: the provider catalogue, the workspaces' provider instances and their models,
/// the default models (WP-2.1), the model resolver with its client cache (WP-2.2), and the gateway pipelines that meter,
/// trace, redact and rate-limit every model call (WP-2.3). The API host registers it; its
/// routes are mapped with every module's.
/// </summary>
public static class ModelsModule
{
    /// <summary>
    /// Registers the module: its context, the catalogue of the installed model-provider plugins, the discovery cache and
    /// connection checks, the handlers, the operator's platform defaults (<c>PrismRag:Models</c>), the model resolver
    /// (<see cref="Contracts.IModelResolver"/>) and its client cache, the gateway (<c>PrismRag:Models:Gateway</c>) with the
    /// usage queue and its flush service, the token counters (<see cref="ITokenCounterProvider"/>), and the routes.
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
        services.AddOptions<GatewayOptions>().Bind(configuration.GetSection(GatewayOptions.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<GatewayOptions>, GatewayOptionsValidator>();
        services.AddSingleton<UsageChannel>();
        services.TryAddSingleton<IUsageSink, DiscardingUsageSink>();
        services.AddHostedService<UsageFlushService>();
        services.AddSingleton<RateLimiterRegistry>();
        services.AddSingleton<ChatClientPipelineBuilder>();
        services.AddSingleton<EmbeddingPipelineBuilder>();
        services.AddSingleton<TelemetryContentPolicy>();
        services.AddSingleton<ModelGateway>();
        services.TryAddSingleton<ITokenCounterProvider, TokenCounterProvider>();
        services.AddSetting(TelemetryContentPolicy.WorkspaceOptIn);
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
