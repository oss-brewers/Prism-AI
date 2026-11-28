using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Conversations.Endpoints;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Conversations;

/// <summary>
/// The Conversations module as a host sees it: assistants (WP-4.6), and with the later work packages of Phase 4 their
/// conversations and messages. The API host registers its routes.
/// </summary>
public static class ConversationsModule
{
    /// <summary>Registers the module: its context, the handlers, the resolver of an assistant for the permission filter, and the routes.</summary>
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ConversationsDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(ConversationsModule).Assembly);
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, AssistantRefResolver>();
        services.AddEndpointModule<ConversationsEndpointModule>();
        return services;
    }
}
