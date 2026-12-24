using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Diagnostics;
using Prism.Workflows.Api;

namespace Prism.Agents.Server;

/// <summary>Maps Prism-Agents on a host's ASP.NET Core application (design 11, section 9; DX-4). The package adds no authentication: the host's
/// schemes authenticate every request, and the host chains its own <c>RequireAuthorization()</c> on the group returned. Every route resolves
/// the tenant from the credential with the host's <c>ITenantResolver</c>, refuses a request with none, and calls the same gate as the library's
/// interfaces; every refusal is problem details with the stable <c>code</c>, <c>retryable</c> and the trace identifier.</summary>
public static class PrismAgentsEndpoints
{
    /// <summary>The liveness route of the suite contract.</summary>
    public const string LivePath = "/health/live";

    /// <summary>The readiness route of the suite contract: the checks tagged <c>ready</c>.</summary>
    public const string ReadyPath = "/health/ready";

    /// <summary>Maps the routes of design 11, section 9 under <paramref name="prefix"/>: start a run (its event stream with
    /// <c>Accept: text/event-stream</c>), read and list runs, the event stream (resumable from <c>Last-Event-ID</c>), the result and the files of a
    /// run; the approval request, an approver's edit and the decision, the queue of approvals, the answer to a question; cancel, suspend and
    /// resume; the caller's tenant's settings, approval policy and quotas, and the deletion of its data; and, for an operator, the tenants and the
    /// runs across them. With <see cref="PrismAgentsServerOptions.MapHealthChecks"/> and the host's health checks, <c>/health/live</c> and
    /// <c>/health/ready</c> are mapped at the root, open to every caller. Outside the development environment the routes are not mapped on an
    /// application with no authentication scheme.</summary>
    /// <param name="endpoints">The host's application.</param>
    /// <param name="prefix">The prefix of the routes, such as <c>/agents-api</c>; none by default.</param>
    /// <param name="configure">The limits of the routes.</param>
    /// <returns>The group of the routes, on which the host chains its authorisation.</returns>
    /// <exception cref="InvalidOperationException">The application has no authentication scheme and is not in the development environment.</exception>
    public static RouteGroupBuilder MapPrismAgents(this IEndpointRouteBuilder endpoints, string prefix = "", Action<PrismAgentsServerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);
        var options = Options(configure);
        RequireAuthentication(endpoints.ServiceProvider);
        var server = new ServerContext(options, prefix);

        var group = endpoints.MapGroup(prefix);
        group.AddEndpointFilter(new TenantFilter());
        RunRoutes.Map(group, server);
        ControlRoutes.Map(group, server);
        TenantRoutes.Map(group, server);

        if (options.MapHealthChecks && endpoints.ServiceProvider.GetService<HealthCheckService>() is not null)
        {
            endpoints.MapHealthChecks(LivePath, new HealthCheckOptions { Predicate = r => r.Tags.Contains(PrismAgentsHealthTags.Live) }).AllowAnonymous().ExcludeFromDescription();
            endpoints.MapHealthChecks(ReadyPath, new HealthCheckOptions { Predicate = r => r.Tags.Contains(PrismAgentsHealthTags.Ready) }).AllowAnonymous().ExcludeFromDescription();
        }

        return group;
    }

    /// <summary>Maps Prism AI Workflow's own HTTP interface under <paramref name="prefix"/>, for a host on the Prism AI Workflow run host
    /// (<c>UsePrismWorkflowHost</c>), behind this package's filter (design 11, section 9; ADR-025): only the approval list and the decision; the
    /// read, the timeline (<c>/instances/{id}/logs</c>), the cancel, the suspend and the resume of an instance; and the node configuration of
    /// <c>tool:</c> and <c>risk:</c> subjects are served, each with the tenant set from the credential, a 404 for an instance or an approval of
    /// another tenant, and the permission of the library's matching operation. Every other route of that interface answers 404. Outside the
    /// development environment the routes are not mapped on an application with no authentication scheme.</summary>
    /// <param name="endpoints">The host's application.</param>
    /// <param name="prefix">The prefix of the routes, such as <c>/workflow-api</c>.</param>
    /// <returns>The group of the routes, on which the host chains its authorisation.</returns>
    /// <exception cref="InvalidOperationException">The application has no authentication scheme and is not in the development environment.</exception>
    public static RouteGroupBuilder MapPrismAgentsWorkflowApi(this IEndpointRouteBuilder endpoints, string prefix)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);
        RequireAuthentication(endpoints.ServiceProvider);
        var group = endpoints.MapGroup(prefix);
        group.AddEndpointFilter(new WorkflowApiFilter(prefix));

        // The host's authentication applies through this group; the filter in front sets the tenant and checks the permission, so Prism AI
        // Workflow's own policy is not needed, and its tenant header is never honoured.
        group.MapWorkflowApi(WorkflowApiGroups.Instances | WorkflowApiGroups.Control | WorkflowApiGroups.Approvals | WorkflowApiGroups.NodeConfiguration,
            authorizationPolicy: null, o =>
            {
                o.AllowAnonymous = true;
                o.AllowTenantHeader = false;
            });
        return group;
    }

    /// <summary>Adds what the routes use beyond the engine: the host's health checks with Prism-Agents' own (<c>AddPrismAgentsHealthChecks</c>), so
    /// that <c>/health/live</c> and <c>/health/ready</c> are mapped.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="healthCheckTimeout">The time limit of each check; two seconds when null.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddPrismAgentsServer(this IServiceCollection services, TimeSpan? healthCheckTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHealthChecks().AddPrismAgentsHealthChecks(healthCheckTimeout);
        return services;
    }

    private static PrismAgentsServerOptions Options(Action<PrismAgentsServerOptions>? configure)
    {
        var options = new PrismAgentsServerOptions();
        configure?.Invoke(options);
        options.Validate();
        return options;
    }

    // The package adds no authentication, and refuses to serve runs on a pipeline that has none, outside development (design 11, section 9).
    private static void RequireAuthentication(IServiceProvider services)
    {
        var schemes = services.GetService<IAuthenticationSchemeProvider>() is null ? 0 : services.GetService<IOptions<AuthenticationOptions>>()?.Value.Schemes.Count() ?? 0;
        if (schemes == 0 && services.GetService<IHostEnvironment>()?.IsDevelopment() != true)
        {
            throw new InvalidOperationException(
                "The routes of Prism-Agents are not mapped on an application with no authentication: the package adds none of its own. Add the host's scheme with AddAuthentication, or run in the development environment.");
        }
    }
}
