using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Channels.Application;
using PrismRag.Channels.Endpoints;
using PrismRag.Channels.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Channels;

/// <summary>
/// The Channels module as a host sees it (WP-8.6): channels of assistants and agents on chat platforms, the platforms the
/// plugins bring, the webhook route, the job that answers a message, the dispatcher, and the runtime that holds the
/// long-lived connections (role <c>channels</c>).
/// </summary>
public static class ChannelsModule
{
    /// <summary>Registers the module: its context, the catalogue, the channels, the message job, the dispatcher, the runtime and the routes.</summary>
    public static IServiceCollection AddChannelsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ChannelsDbContext>();
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<ChannelCatalog>();
        services.AddScoped<ChannelService>();
        services.AddScoped<ChannelWebhookReceiver>();
        services.AddOptions<ChannelDispatchOptions>().Bind(configuration.GetSection(ChannelDispatchOptions.Section));
        services.AddOptions<ChannelRuntimeOptions>().Bind(configuration.GetSection(ChannelRuntimeOptions.Section));
        services.AddSingleton<ChannelDispatcher>();
        services.AddJobHandler<ChannelMessageJob, ChannelMessageJobHandler>();
        services.AddSingleton<ChannelRuntimeService>();
        services.AddHostedService(provider => provider.GetRequiredService<ChannelRuntimeService>());
        services.AddEndpointModule<ChannelsEndpointModule>();
        return services;
    }
}
