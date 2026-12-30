using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps;

/// <summary>The registration of the Apps module.</summary>
public static class AppsServiceCollectionExtensions
{
    /// <summary>Adds the module's stores, over the store's data source.</summary>
    public static IServiceCollection AddPrismStudioApps(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAppStore, PostgreSqlAppStore>();
        services.TryAddSingleton<ISessionStore, PostgreSqlSessionStore>();
        services.TryAddSingleton<IRunLinkStore, PostgreSqlRunLinkStore>();
        services.TryAddSingleton<IRunIdempotency, PostgreSqlRunIdempotency>();
        services.TryAddSingleton<Running.IWorkspaceStates, PostgreSqlWorkspaceStates>();
        services.TryAddSingleton<Running.AppRunner>();
        services.TryAddSingleton<Running.IAppRunner>(sp => sp.GetRequiredService<Running.AppRunner>());
        services.TryAddSingleton<Projection.IEventProjector, Projection.AgentsEventProjector>();
        services.TryAddSingleton<Following.IRunFollowing, Following.RunFollowQueue>();
        services.TryAddSingleton<Following.RunTurnWriter>();
        services.TryAddSingleton(sp => new Running.RunComponents(sp.GetRequiredService<IAgentPlane>(), sp.GetRequiredService<Stores.IRunLinkStore>(),
            sp.GetRequiredService<Projection.IEventProjector>(), sp.GetService<IRunPlane>(),
            sp.GetService<IContextPlane>() is { IsAvailable: true } ? sp.GetService<Running.TurnCitations>() : null));

        // Knowledge at run time (T10.5): who a run acts for, the passages it retrieved, and the citations of its turn, which ask the context plane only
        // for a run that retrieved something.
        services.TryAddSingleton<IRunIdentities, Running.RunIdentities>();
        services.TryAddSingleton<IRunPassages, Prism.Studio.Stores.PostgreSql.PostgreSqlRunPassages>();
        services.TryAddSingleton(sp => new Running.TurnCitations(sp.GetRequiredService<IRunPassages>(), sp.GetRequiredService<IContextPlane>(),
            sp.GetRequiredService<IAgentPlane>(), sp.GetService<IRunIdentities>()));
        services.TryAddSingleton<Streams.RunStreams>();
        services.TryAddSingleton(new Streams.StreamLimits());
        services.TryAddSingleton<Following.IRunWatch, Following.PostgreSqlRunWatch>();
        services.TryAddSingleton<Infrastructure.Tenancy.ISystemScopeAuditor, Infrastructure.Tenancy.LoggingSystemScopeAuditor>();
        services.TryAddSingleton<Infrastructure.Tenancy.SystemScope>();
        services.TryAddSingleton<Following.LeaveCanceller>();

        // The chat app's back end (T9.1).
        services.TryAddSingleton<IConversationStore, PostgreSqlConversationStore>();
        services.TryAddSingleton<IAttachmentStore, PostgreSqlAttachmentStore>();
        services.TryAddSingleton<Chat.IAfterTurn, Chat.AfterTurnQueue>();
        services.TryAddSingleton<Chat.ChatService>();
        services.TryAddSingleton<Chat.ChatRoutes>();
        services.AddEndpointModule<Chat.ChatEndpoints>();

        // T11.1: the run list, the trace read from the components, and reruns.
        services.TryAddSingleton<IRunList, PostgreSqlRunList>();
        services.AddOptions<Tracing.RunTraceOptions>().BindConfiguration(Tracing.RunTraceOptions.Section);
        services.TryAddSingleton(sp => new Tracing.RunTraces(sp.GetRequiredService<IAgentPlane>(), sp.GetService<IRunPlane>(), sp.GetService<IModelPlane>(),
            sp.GetService<Microsoft.Extensions.Options.IOptions<Tracing.RunTraceOptions>>()?.Value, sp.GetService<TimeProvider>()));
        services.TryAddSingleton(sp => new Running.RunReruns(sp.GetRequiredService<IRunLinkStore>(), sp.GetRequiredService<IRunList>(), sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IAgentPlane>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<IRunPlane>(), sp.GetService<Following.IRunFollowing>()));

        // The public routes of shared and embedded apps, and the launcher script (T9.2).
        services.TryAddSingleton<Public.PublicVisitors>();
        services.TryAddSingleton<Public.PublicLauncher>();
        services.TryAddSingleton<Public.PublicRoutes>();
        services.AddEndpointModule<Public.PublicEndpoints>();

        // The search apps (T10.6): no run; the context plane and the model plane.
        services.TryAddSingleton<Search.ISearchLayers, Search.PostgreSqlSearchLayers>();
        services.TryAddSingleton<Search.SearchService>();
        services.TryAddSingleton<Search.SearchRoutes>();
        services.AddEndpointModule<Search.SearchEndpoints>();

        // The OpenAI form (T9.5).
        services.TryAddSingleton<OpenAi.OpenAiForm>();
        services.TryAddSingleton<OpenAi.OpenAiRoutes>();
        services.AddEndpointModule<OpenAi.OpenAiEndpoints>();

        // The Apps module's parts of the retention and of a person's requests (T11.6).
        services.TryAddSingleton<Stores.PostgreSqlAttachmentStore>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IRetentionParticipant, Chat.AppsRetention>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IPrivacyParticipant, Chat.AppsPrivacy>());
        services.TryAddSingleton<Workspaces.ISubjectRuns, Chat.SubjectRuns>();

        // The runs the inbox's items wait in (T11.2).
        services.TryAddSingleton<IInboxRuns, Stores.PostgreSqlInboxRuns>();

        // The cases of evaluation sets as runs, and what a run gives a new case (T11.5).
        services.TryAddSingleton<IEvaluationCaseRunner>(sp => new Running.EvaluationCaseRunner(sp.GetRequiredService<Running.AppRunner>(), sp.GetRequiredService<IAgentPlane>(),
            sp.GetRequiredService<IRunLinkStore>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<IRunPlane>()));
        services.TryAddSingleton<IRunCaseSources>(sp => new Running.RunCaseSources(sp.GetRequiredService<IRunLinkStore>(), sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IAgentPlane>(), sp.GetService<IRunPlane>()));

        // The runs the gateway's ledger names, for usage by app and by design (T11.3).
        services.TryAddSingleton<IUsageRuns, Stores.PostgreSqlUsageRuns>();
        services.TryAddSingleton<Stores.IRunChildren, Stores.PostgreSqlRunChildren>();
        services.TryAddSingleton<IEvaluationGateUsers, Stores.PostgreSqlEvaluationGateUsers>();

        // The runner as the Channels module uses it (T9.6).
        services.TryAddSingleton<IChannelRuns, Running.ChannelRuns>();
        return services;
    }

    /// <summary>Adds the apps role's background work: the run follower, and the reconciliation and partition maintenance under a lease.</summary>
    public static IServiceCollection AddPrismStudioAppsRole(this IServiceCollection services, Action<Following.FollowerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new Following.FollowerOptions();
        configure?.Invoke(options);
        services.AddPrismStudioApps();
        services.TryAddSingleton(options);
        services.TryAddSingleton<Following.RunFollower>();
        services.TryAddSingleton<Following.RunReconciler>();
        services.TryAddSingleton<Following.PartitionMaintenance>();
        services.AddHostedService<Following.RunFollowerService>();
        services.TryAddSingleton<Chat.AfterTurnWorker>();
        services.TryAddSingleton<Chat.SessionRetention>();
        services.AddHostedService<Following.AppsMaintenanceService>();
        services.AddHostedService<Chat.AfterTurnService>();

        // The triggers' work (T9.4): schedules, event subscriptions and outbound webhooks.
        Triggers.TriggersServiceCollectionExtensions.AddPrismStudioTriggerWork(services);
        return services;
    }
}
