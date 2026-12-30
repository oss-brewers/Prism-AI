using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Credentials;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces;

/// <summary>Registers the Workspaces module.</summary>
public static class WorkspacesServiceCollectionExtensions
{
    /// <summary>Adds the workspace context, the tenancy options, the development keys (T3.5, until T4.7), the policy (T4.4) and, in single mode,
    /// the bootstrap workspace.</summary>
    public static IServiceCollection AddPrismStudioWorkspaces(this IServiceCollection services, StudioTenancyOptions tenancy, DevelopmentKeys? development = null,
        DeploymentPolicy? policy = null, ServiceTokenOptions? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenancy);
        services.TryAddSingleton(tenancy);
        services.TryAddSingleton(development ?? DevelopmentKeys.None);
        services.TryAddSingleton<IWorkspaceContext, WorkspaceContext>();

        // Studio's records go through the agent plane where it is in process, and into the audit outbox where it is not (T4.8; L06, section 9).
        services.TryAddSingleton<IStudioAuditor>(sp => sp.GetService<IAgentPlane>() is { } agents ? new PlaneAuditor(agents) : sp.GetRequiredService<OutboxAuditor>());
        services.AddPrismStudioPolicy(policy);
        services.TryAddSingleton<WorkspaceLifecycle>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.ISystemHealthContributor, Lifecycle.ProvisioningHealth>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.IDeploymentHealthContributor, Lifecycle.DeploymentProvisioningHealth>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Operations.IOperationSource, Lifecycle.WorkspaceOperationSource>());
        services.AddEndpointModule<LifecycleEndpoints>();

        // Workspaces, members, invitations and the operator's routes (T4.2). The reader answers the Identity module's contracts, registered
        // before its defaults (which it adds with TryAdd).
        services.TryAddSingleton(sp => sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?.GetSection(Members.WorkspaceSettings.Section)
            .Get<Members.WorkspaceSettings>() ?? new Members.WorkspaceSettings());
        services.TryAddSingleton<Members.MembershipReader>();
        services.Replace(ServiceDescriptor.Singleton<Identity.Contracts.IUserWorkspaces>(sp => sp.GetRequiredService<Members.MembershipReader>()));
        services.Replace(ServiceDescriptor.Singleton<Identity.Contracts.IRegistrationInvitations>(sp => sp.GetRequiredService<Members.MembershipReader>()));
        services.Replace(ServiceDescriptor.Singleton<Identity.Contracts.IAccountWorkspaces, Members.AccountWorkspaces>());
        services.TryAddScoped<Members.MemberService>();
        services.TryAddScoped<Members.AdminWorkspaces>();
        services.AddEndpointModule<Members.WorkspaceEndpoints>();

        // Permissions and grants (T4.3): the check of L08, section 3.1, with the grants read once for a request (kept in the request's items).
        services.AddHttpContextAccessor();
        services.TryAddSingleton<Permissions.PermissionService>();
        services.TryAddSingleton<IPermissionService>(provider => provider.GetRequiredService<Permissions.PermissionService>());
        services.TryAddScoped<Permissions.GrantService>();
        services.TryAddScoped<Permissions.GroupService>();
        services.AddEndpointModule<Permissions.PermissionEndpoints>();

        // Keys, embed tokens, secrets and service tokens (T4.7).
        services.AddPrismStudioServiceTokens(tokens);
        services.TryAddSingleton<CredentialStore>();
        services.TryAddSingleton<CredentialService>();

        // The search of a workspace (L10, section 8): the modules' sources, ranked and paged by one route.
        services.TryAddScoped<Search.WorkspaceSearchService>();
        services.AddEndpointModule<Search.WorkspaceSearchEndpoints>();

        // A key reaches the routes open to keys, within its scope (L08, section 1.2): the gate of every workspace's route.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkspaceRouteGate, KeyRouteGate>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkspaceErasure, SecretErasure>());
        services.AddEndpointModule<CredentialEndpoints>();
        if (tenancy.Mode == TenancyMode.Single)
        {
            services.AddHostedService<SingleWorkspaceBootstrap>();
        }

        return services;
    }

    /// <summary>Adds the deployment's policy, the store of workspaces' policies, its reader and its routes.</summary>
    public static IServiceCollection AddPrismStudioPolicy(this IServiceCollection services, DeploymentPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(policy ?? new DeploymentPolicy());
        services.TryAddSingleton<PostgreSqlPolicyStore>();
        services.TryAddSingleton<IPolicyReader>(sp => sp.GetRequiredService<PostgreSqlPolicyStore>());
        services.TryAddSingleton<PolicyService>();
        services.TryAddSingleton<PolicyPreview>();
        services.AddEndpointModule<PolicyEndpoints>();

        // T11.6: the retention and a person's requests.
        services.AddOptions<Retention.RetentionBounds>().BindConfiguration(Retention.RetentionBounds.Section);
        services.TryAddSingleton<Retention.RetentionStore>();
        services.TryAddSingleton<Retention.RetentionService>();
        services.TryAddSingleton<IWorkspaceSettingsPackaging, WorkspaceSettingsPackaging>();
        services.TryAddSingleton<Retention.PrivacyStore>();
        services.TryAddSingleton<Retention.DeletedAccountCompletion>();
        services.TryAddSingleton<Retention.PrivacyService>();
        services.AddEndpointModule<Retention.RetentionEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Operations.IOperationSource, Retention.PrivacyOperations>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPrivacyParticipant, Retention.MembershipPrivacy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPrivacyParticipant, Retention.AgentsPrivacy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPrivacyParticipant, Retention.ContextPrivacy>(sp =>
            new Retention.ContextPrivacy(sp.GetService<IContextPlane>() ?? NullContextPlane.Instance, sp.GetRequiredService<IContextBindingSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, Retention.RetentionWork>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, Retention.PrivacyWorker>());

        // A person whose account is deleted (a SCIM deletion) is erased in each of their workspaces as an administrator's request would.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Messaging.IIntegrationEventHandler, Retention.UserDeletedPrivacyHandler>());

        // The projection of the policy into the components (T4.6): the wanted versions rise in the transaction of a change, the screens read
        // where each component stands, and a process without the planes asks the saga's job to apply.
        services.TryAddSingleton<ProjectionVersions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPolicyChangeParticipant, ProjectionVersions>(sp => sp.GetRequiredService<ProjectionVersions>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProjectionStateReader, ProjectionStateReader>());
        services.TryAddSingleton<IProjectionTrigger, JobProjectionTrigger>();
        services.TryAddSingleton<IProjectionNotifier, ProjectionNotifier>();
        return services;
    }

    /// <summary>Adds the saga of a workspace's life (T4.5), for a process that holds the planes: the saga, its applier, the auditor over the agent
    /// plane, and the service that runs its jobs and its periodic pass.</summary>
    public static IServiceCollection AddPrismStudioWorkspaceSaga(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProvisioningApplier, SettingsProjector>();
        services.TryAddSingleton<IStudioAuditor, PlaneAuditor>();
        services.TryAddSingleton<WorkspaceSaga>();
        services.TryAddSingleton<WorkspaceSagaService>();
        services.AddHostedService(sp => sp.GetRequiredService<WorkspaceSagaService>());

        // With the planes in process, a change is applied in the request (L06, section 5).
        services.Replace(ServiceDescriptor.Singleton<IProjectionTrigger, InProcessProjectionTrigger>());
        return services;
    }

    /// <summary>Adds the source of service tokens (T4.7; L06, section 2.2), for every process that calls a component over HTTP or retrieves as a
    /// run's user.</summary>
    public static IServiceCollection AddPrismStudioServiceTokens(this IServiceCollection services, ServiceTokenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(options ?? new ServiceTokenOptions());
        services.TryAddSingleton<IServiceTokenSource, ServiceTokenSource>();
        return services;
    }

    /// <summary>Takes the workspace of each request from its path.</summary>
    public static IApplicationBuilder UsePrismStudioWorkspaces(this IApplicationBuilder app) =>
        app.UseMiddleware<PublicAppMiddleware>().UseMiddleware<WorkspaceRequestMiddleware>();
}
