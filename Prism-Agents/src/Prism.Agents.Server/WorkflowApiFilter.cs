using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace Prism.Agents.Server;

/// <summary>The filter in front of Prism AI Workflow's own routes (design 11, section 9; design 08, section 3.10; ADR-025). Those routes check no
/// permission, and <c>MapWorkflowApi</c> maps a group of routes or none, so the filter holds what is allowed: the approval list and the decision;
/// the read, the timeline, the cancel, the suspend and the resume of an instance; and the configuration of <c>tool:</c> and <c>risk:</c> subjects.
/// Every other route answers 404, as a route that is not mapped. For an allowed route it sets the tenant from the credential, overriding any tenant
/// header or claim; loads the instance or the approval a route names and answers 404 unless it is the caller's tenant's; and demands the route's
/// permission through the library's gate, on the run where there is one.</summary>
internal sealed class WorkflowApiFilter(string prefix) : IEndpointFilter
{
    private readonly string _prefix = Normalize(prefix);

    /// <summary>The allowed routes, by method and pattern relative to the prefix, with the permission each needs and what it names.</summary>
    internal static readonly IReadOnlyList<WorkflowRoute> Allowed =
    [
        new("GET", "/approvals", Permissions.ApprovalsDecide, WorkflowTarget.None),
        new("POST", "/approvals/{approvalId}/decision", Permissions.ApprovalsDecide, WorkflowTarget.Approval),
        new("GET", "/instances/{id}", Permissions.RunsRead, WorkflowTarget.Instance),
        new("GET", "/instances/{id}/logs", Permissions.RunsRead, WorkflowTarget.Instance),
        new("POST", "/instances/{id}/cancel", Permissions.RunsCancel, WorkflowTarget.Instance),
        new("POST", "/instances/{id}/suspend", Permissions.RunsSuspend, WorkflowTarget.Instance),
        new("POST", "/instances/{id}/resume", Permissions.RunsSuspend, WorkflowTarget.Instance),
        new("GET", "/workflows/{name}/versions/{version}/nodes", Permissions.SettingsRead, WorkflowTarget.None),
        new("PUT", "/workflows/{name}/versions/{version}/nodes/{executorId}", Permissions.PolicyWrite, WorkflowTarget.Subject),
        new("DELETE", "/workflows/{name}/versions/{version}/nodes/{executorId}", Permissions.PolicyWrite, WorkflowTarget.Subject),
    ];

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        try
        {
            var pattern = Normalize((http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? string.Empty);
            var route = Allowed.FirstOrDefault(r => string.Equals(r.Method, http.Request.Method, StringComparison.OrdinalIgnoreCase)
                && string.Equals(pattern, Normalize(_prefix + r.Pattern), StringComparison.Ordinal));
            if (route is null)
            {
                return Results.NotFound();
            }

            if (await ServerRequest.ResolveTenantAsync(http) is not { } tenant)
            {
                return ServerRequest.Unresolved(http);
            }

            // Prism AI Workflow reads the tenant from the credential's tenant_id claim: the resolved tenant replaces any the caller brought.
            Bind(http, tenant);
            ResourceRef? resource = null;
            switch (route.Target)
            {
                case WorkflowTarget.Instance:
                    if (await InstanceAsync(http, tenant, Value(http, "id")) is not { } instance)
                    {
                        return Results.NotFound();
                    }

                    resource = Resource(instance);
                    break;
                case WorkflowTarget.Approval:
                    if (await ApprovalAsync(http, tenant, Value(http, "approvalId")) is not { } approval)
                    {
                        return Results.NotFound();
                    }

                    resource = await InstanceAsync(http, tenant, approval.InstanceId) is { } owner ? Resource(owner) : new ResourceRef("approval", approval.ApprovalId);
                    break;
                case WorkflowTarget.Subject:
                    // Only the gates of an agent's tools and risk classes are a tenant's to configure.
                    var subject = Value(http, "executorId");
                    if (!subject.StartsWith("tool:", StringComparison.Ordinal) && !subject.StartsWith("risk:", StringComparison.Ordinal))
                    {
                        return Results.NotFound();
                    }

                    break;
            }

            await http.RequestServices.GetRequiredService<IPermissionGate>().DemandAsync(http.User, tenant, route.Permission, resource, http.RequestAborted);
            return await next(context);
        }
        catch (Exception exception) when (TenantFilter.Problem(http, exception) is { } problem)
        {
            return problem;
        }
    }

    private static string Normalize(string pattern) => "/" + pattern.Trim('/');

    private static string Value(HttpContext http, string name) => http.GetRouteValue(name)?.ToString() ?? string.Empty;

    private static void Bind(HttpContext http, TenantId tenant)
    {
        http.Request.Headers.Remove(WorkflowApiOptions.TenantHeader);
        var identities = http.User.Identities.Select(identity =>
        {
            var copy = identity.Clone();
            foreach (var claim in copy.FindAll(WorkflowApiOptions.TenantClaim).ToList())
            {
                copy.RemoveClaim(claim);
            }

            return copy;
        }).ToList();
        identities.Add(new ClaimsIdentity(new[] { new Claim(WorkflowApiOptions.TenantClaim, tenant.Value) }));
        http.User = new ClaimsPrincipal(identities);
    }

    private static async ValueTask<WorkflowInstance?> InstanceAsync(HttpContext http, TenantId tenant, string id)
    {
        using var scope = TenantScope.Begin(tenant.Value);
        var instance = await http.RequestServices.GetRequiredService<IInstanceStore>().GetAsync(id, http.RequestAborted);
        return instance is not null && string.Equals(instance.TenantId, tenant.Value, StringComparison.Ordinal) ? instance : null;
    }

    private static async ValueTask<ApprovalRequest?> ApprovalAsync(HttpContext http, TenantId tenant, string id)
    {
        using var scope = TenantScope.Begin(tenant.Value);
        var approval = await http.RequestServices.GetRequiredService<IApprovalStore>().GetAsync(id, http.RequestAborted);
        return approval is not null && string.Equals(approval.TenantId, tenant.Value, StringComparison.Ordinal) ? approval : null;
    }

    // An instance of an agent's run is correlated by the run's identifier (design 08, section 3.2); another instance is named as itself.
    private static ResourceRef Resource(WorkflowInstance instance) =>
        RunId.TryParse(instance.CorrelationId, out var run) ? ResourceRef.Run(run) : new ResourceRef("instance", instance.InstanceId);
}

/// <summary>What an allowed route of Prism AI Workflow names.</summary>
internal enum WorkflowTarget
{
    None,
    Instance,
    Approval,
    Subject,
}

/// <summary>An allowed route of Prism AI Workflow.</summary>
internal sealed record WorkflowRoute(string Method, string Pattern, string Permission, WorkflowTarget Target);
