using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Endpoints;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Messaging;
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

        // Runs, sessions and attachments (WP-6.4).
        services.AddOptions<AgentsOptions>().BindConfiguration(AgentsOptions.Section)
            .Validate(options => options.HistoryTokenBudget >= 0 && options.AttachmentLifetime > TimeSpan.Zero && options.MaximumAttachmentBytes > 0 && options.RetentionInterval > TimeSpan.Zero, $"{AgentsOptions.Section}: the history budget is not negative, and the lifetimes, the retention interval and the largest attachment are more than zero.")
            .ValidateOnStart();
        services.TryAddSingleton<DebugCanvases>();
        services.AddScoped<AgentRuns>();
        services.AddScoped<IAgentCompletions, AgentCompletions>();
        services.AddScoped<Sessions>();
        services.AddScoped<Attachments>();
        services.TryAddScoped<PrismRag.AI.Conversations.IAgentSessionStore, AgentSessionStore>();
        services.TryAddScoped<PrismRag.AI.Agents.ISubAgentDirectory, Application.SubAgentDirectory>();
        services.AddIntegrationEventHandler<RunCompleted, RunCompletedRecorder, AgentsDbContext>(RunCompletedRecorder.Consumer);
        services.AddSingleton<RunHistoryRetentionJob>();
        services.AddHostedService(provider => provider.GetRequiredService<RunHistoryRetentionJob>());
        services.AddEndpointModule<RunEndpointModule>();

        // Quotas, retention and export (WP-9.3): the runs a quota admits, the runs going, the purge of runs, sessions and
        // deleted agents past the workspace's retention, and the agents of a workspace export.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunQuota, QuotaRunAdmission>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IQuotaMeasure, ConcurrentRunMeasure>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IRetentionPurger, AgentRunHistoryPurger>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IRetentionPurger, AgentSessionPurger>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IRetentionPurger, DeletedAgentPurger>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.IWorkspaceExportContributor, AgentExportContributor>());

        // The tool framework (WP-6.8): the catalogue, the credentials, and the activator that makes an Agent node's tools.
        services.AddGuardedHttp(configuration);
        services.TryAddSingleton<ToolCatalog>();
        services.AddScoped<ToolCredentials>();
        services.TryAddScoped<PrismRag.AI.Agents.IAgentToolSource, ToolActivator>();
        services.AddEndpointModule<ToolEndpointModule>();

        // The MCP servers (WP-6.9); the plugin tools.mcp connects to them.
        services.AddOptions<PrismRag.AI.Agents.McpOptions>().BindConfiguration(PrismRag.AI.Agents.McpOptions.Section);
        services.AddScoped<McpServers>();
        services.TryAddScoped<PrismRag.AI.Agents.IMcpServerDirectory, McpServerDirectory>();

        // Webhooks, publishing and embed tokens (WP-6.11).
        services.AddOptions<WebhookOptions>().BindConfiguration(WebhookOptions.Section);
        services.AddSingleton<WebhookSecurityValidator>();
        services.AddSingleton<WebhookReceiver>();
        services.AddScoped<Webhooks>();
        services.AddScoped<Publishing>();
        services.AddEndpointModule<PublishingEndpointModule>();

        // Schedules (WP-8.10): the runner starts the due ones on a host with the scheduler role.
        services.AddScoped<AgentSchedules>();
        services.AddOptions<ScheduleRunnerOptions>().BindConfiguration(ScheduleRunnerOptions.Section)
            .Validate(options => options.PollInterval > TimeSpan.Zero && options.PollInterval <= TimeSpan.FromSeconds(60) && options.Grace >= options.PollInterval && options.Lease > TimeSpan.Zero && options.Batch > 0, $"{ScheduleRunnerOptions.Section}: the poll interval is more than zero and at most 60 seconds, the grace at least the interval, and the lease and batch more than zero.")
            .ValidateOnStart();
        services.AddSingleton<ScheduleRunner>();
        services.AddHostedService(provider => provider.GetRequiredService<ScheduleRunner>());

        // Skill spaces (WP-10.6, FR-TOOL-030): folders of the file manager whose skills an Agent node loads on demand.
        services.AddScoped<SkillIndexer>();
        services.AddScoped<SkillSpaces>();
        services.AddScoped<SkillSearch>();
        services.TryAddScoped<PrismRag.AI.Skills.ISkillSpaceReader, SkillSpaceReader>();
        services.AddEndpointModule<SkillSpaceEndpointModule>();
        return services;
    }
}
