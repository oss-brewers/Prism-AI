using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.AI.Conversations;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Endpoints;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Conversations;

/// <summary>
/// The Conversations module as a host sees it: assistants (WP-4.6), their conversations and messages (WP-4.7), and with
/// the later work packages of Phase 4 the answers. The API host registers its routes; the worker runs the title job.
/// </summary>
public static class ConversationsModule
{
    /// <summary>Registers the module: its context, the handlers, the resolver of an assistant for the permission filter, the history reader, the title job, and the routes.</summary>
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ConversationsDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(ConversationsModule).Assembly);
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, AssistantRefResolver>();
        services.AddScoped<IConversationHistoryReader, ConversationHistoryReader>();
        services.AddJobHandler<ConversationTitleJob, ConversationTitleJobHandler>();
        services.AddEndpointModule<ConversationsEndpointModule>();
        return services;
    }
}
