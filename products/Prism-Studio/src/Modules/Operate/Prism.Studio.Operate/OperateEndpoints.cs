using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Health;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Operate.Audit;
using Prism.Studio.Operate.Health;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate;

/// <summary>The audit trail, operations and health routes of a workspace (design 08, section 2.5; T11.4), and the health of the deployment for
/// its operator (design 12, section 6.13).</summary>
public sealed class OperateEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapWorkspaceGroup("audit", "Operate").MapGet("/", async (AuditTrailService audit, string? actor, string? action, string? target, string? run,
                string? from, string? to, string? cursor, int? limit, CancellationToken ct) =>
                (await audit.SearchAsync(new AuditFilter { Actor = actor, Action = action, Target = target, Run = run, From = from, To = to }, cursor, limit ?? 50, ct)).ToHttpResult())
            .WithName("SearchAudit").WithSummary("The workspace's audit records, oldest first: by actor, action, target, run and period.")
            .Produces<Page<AuditItem>>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapWorkspaceGroup("audit:verify", "Operate").MapPost("/", async (AuditTrailService audit, [FromBody] AuditPeriod? body, CancellationToken ct) =>
                (await audit.VerifyAsync(body ?? new AuditPeriod(), ct)).ToHttpResult())
            .WithName("VerifyAudit").WithSummary("Verifies the workspace's audit chain over a period, or the whole chain.")
            .Produces<AuditVerifyResult>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapWorkspaceGroup("audit:export", "Operate").MapPost("/", async (AuditTrailService audit, IWorkspaceContext context, [FromBody] AuditPeriod? body, CancellationToken ct) =>
            {
                var started = await audit.ExportAsync(body ?? new AuditPeriod(), ct);
                return started.IsSuccess
                    ? Results.Accepted($"/api/v1/workspaces/{context.RequireWorkspace().Value}/operations/{started.Value.Id:D}", started.Value)
                    : started.Error!.ToProblem();
            })
            .WithName("ExportAudit").WithSummary("Exports the workspace's audit records over a period, as an operation to follow to its file.")
            .Produces<OperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapWorkspaceGroup("operations", "Operate").MapGet("/{id:guid}", async (IEnumerable<IOperationSource> sources, IWorkspaceContext context, Guid id, CancellationToken ct) =>
            {
                if (context.Principal is null)
                {
                    return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to follow an operation.").ToProblem();
                }

                foreach (var source in sources)
                {
                    if (await source.FindAsync(context.RequireWorkspace(), id, ct) is { } operation)
                    {
                        return Results.Ok(operation);
                    }
                }

                return StudioErrors.Create(StudioErrors.NotFound, "There is no such operation.").ToProblem();
            })
            .WithName("GetOperation").WithSummary("Where an operation stands: an export, a workspace's creation or deletion.")
            .Produces<OperationView>().ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapWorkspaceGroup("exports", "Operate").MapGet("/{file}", async (AuditExportStore exports, IWorkspaceContext context, TimeProvider time, string file, CancellationToken ct) =>
            {
                if (context.Principal is null || !context.Holds(Permission.ReadAudit))
                {
                    return StudioErrors.Create(context.Principal is null ? StudioErrors.AuthRequired : StudioErrors.AuthForbidden, "Only an administrator or the owner reads an audit export.").ToProblem();
                }

                var ws = context.RequireWorkspace();
                return file.EndsWith(".jsonl", StringComparison.Ordinal) && Guid.TryParse(file[..^6], out var id) && await exports.ReadFileAsync(ws, id, time.GetUtcNow(), ct) is { } content
                    ? Results.File(content, "application/x-ndjson", $"audit-{ws.Value}-{id:D}.jsonl")
                    : StudioErrors.Create(StudioErrors.NotFound, "There is no such export, or it has expired.").ToProblem();
            })
            .WithName("GetAuditExport").WithSummary("The file of an audit export that has succeeded, one record a line, for a day.")
            .Produces(StatusCodes.Status200OK, contentType: "application/x-ndjson").ProducesProblem(StatusCodes.Status404NotFound);

        var system = endpoints.MapWorkspaceGroup("system", "Operate");
        system.MapGet("/health", async (SystemHealthService health, CancellationToken ct) => (await health.ReadAsync(ct)).ToHttpResult())
            .WithName("GetSystemHealth").WithSummary("Whether the product is well: each component, provisioning, the audit outbox, the artefact reader.")
            .Produces<SystemHealthView>().ProducesProblem(StatusCodes.Status403Forbidden);
        system.MapGet("/components", async (SystemHealthService health, CancellationToken ct) =>
            {
                var listed = await health.ListAsync(ct);
                return listed.IsSuccess ? Results.Ok(new Page<ComponentItem>(listed.Value)) : listed.Error!.ToProblem();
            })
            .WithName("ListSystemComponents").WithSummary("The deployment's components, with their versions and whether this Studio supports them.")
            .Produces<Page<ComponentItem>>().ProducesProblem(StatusCodes.Status403Forbidden);

        // The deployment's operator (L08, section 2), who may belong to no workspace: the same page, without a workspace's own checks.
        var admin = endpoints.MapApiGroup("admin", "Administration").Protected().AddEndpointFilter(OperatorOnlyAsync);
        admin.MapGet("/health", async (SystemHealthService health, CancellationToken ct) => Results.Ok(await health.ReadDeploymentAsync(ct)))
            .WithName("AdminGetHealth").WithSummary("Whether the product is well, for the deployment's operator: each component, the audit outbox, the artefact reader; no workspace's own checks.")
            .Produces<SystemHealthView>();
        admin.MapGet("/components", async (SystemHealthService health, CancellationToken ct) => Results.Ok(new Page<ComponentItem>(await health.ListDeploymentAsync(ct))))
            .WithName("AdminListComponents").WithSummary("The deployment's components, with their versions and whether this Studio supports them, for the deployment's operator.")
            .Produces<Page<ComponentItem>>();
    }

    // The deployment's operator, signed in with a session (L08, section 2); a key, a provisioning token or a member is refused.
    private static async ValueTask<object?> OperatorOnlyAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var user = invocation.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || !user.HasClaim(IdentityClaimTypes.Credential, CredentialKinds.Session))
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first.").ToProblem();
        }

        return user.HasClaim(IdentityClaimTypes.Operator, "true")
            ? await next(invocation)
            : StudioErrors.Create(StudioErrors.AuthForbidden, "Only the deployment's operator may do this.").ToProblem();
    }
}
