using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.AI.Agents;
using PrismRag.AI.Conversations;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Endpoints;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Conversations;

/// <summary>
/// The Conversations module as a host sees it: assistants (WP-4.6), their conversations and messages (WP-4.7), and with
/// the answers (WP-4.8), and search apps (WP-7.9). The API host registers its routes; the worker runs the title job.
/// </summary>
public static class ConversationsModule
{
    /// <summary>Registers the module: its context, the handlers, the resolver of an assistant for the permission filter, the history reader, the title job, the mapping of its events, the completions, and the routes.</summary>
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ConversationsDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(ConversationsModule).Assembly);
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, AssistantRefResolver>();
        services.AddScoped<PrismRag.Identity.Contracts.IEmbedResourceDatasets, AssistantEmbedDatasets>();
        services.AddScoped<IConversationHistoryReader, ConversationHistoryReader>();
        services.AddJobHandler<ConversationTitleJob, ConversationTitleJobHandler>();
        services.AddSingleton<IIntegrationEventMapper, ConversationsEventMapper>();
        services.AddIntegrationEventHandler<PrismRag.Identity.Contracts.UserDeleted, DeletedUserChats, ConversationsDbContext>(DeletedUserChats.Consumer);

        // Retention and export (WP-9.3): conversations and deleted assistants past the workspace's periods, and the
        // assistants and conversations of a workspace export.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IRetentionPurger, ConversationPurger>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IRetentionPurger, DeletedAssistantPurger>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.IWorkspaceExportContributor, ConversationExportContributor>());

        // The completions (WP-4.8): the agent factory, the answers being given, and their routes.
        services.TryAddSingleton<AgentFactory>();

        // The agentic mode (FR-RET-050) needs the agentic tools, which the retrieval tools plugin registers; without
        // them the builder resolves to nothing and the mode is refused.
        services.TryAddScoped(provider => provider.GetService<IAgenticToolsetBuilder>() is { } toolsets
            ? new AgenticRetrievalAgentBuilder(provider.GetRequiredService<AgentFactory>(), toolsets, provider.GetService<TimeProvider>() ?? TimeProvider.System, provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>())
            : null!);
        services.AddOptions<CompletionOptions>().BindConfiguration(CompletionOptions.Section)
            .Validate(options => options.Heartbeat > TimeSpan.Zero && options.DisconnectGrace >= TimeSpan.Zero && options.Retention >= TimeSpan.Zero && options.DefaultContextWindow > 0, $"{CompletionOptions.Section}: the heartbeat and the context window are more than zero, the grace period and the retention not negative.")
            .ValidateOnStart();
        services.TryAddSingleton<CompletionRuns>();
        services.AddScoped<CompletionService>();
        services.AddScoped<IAssistantCompletionService, AssistantCompletionService>();
        services.AddEndpointModule<CompletionEndpointModule>();
        services.AddEndpointModule<ConversationsEndpointModule>();

        // Attachments, feedback export and publishing (WP-6.14).
        services.AddScoped<ChatAttachments>();
        services.AddScoped<FeedbackExport>();
        services.AddScoped<AssistantPublishing>();
        services.AddEndpointModule<PublishingEndpointModule>();

        // Search apps (WP-7.9).
        services.AddScoped<IResourceRefResolver, SearchAppRefResolver>();
        services.AddScoped<PrismRag.Identity.Contracts.IEmbedResourceDatasets, SearchAppEmbedDatasets>();
        services.AddScoped<SearchApps>();
        services.AddScoped<SearchService>();
        services.AddEndpointModule<SearchAppEndpointModule>();
        return services;
    }
}
