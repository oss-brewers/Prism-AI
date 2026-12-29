using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>Applies each target of creation (L06, section 6): the gateway by an edit that writes the default document where there is none and
/// nothing the second time; Prism-Agents' tenant, which Ensure reads first; nothing yet for the approval policy and Prism AI Workflow, whose
/// settings the projection writes (T4.6).</summary>
public sealed class ComponentProvisioningApplier(IAgentPlane agents, IModelPlane models, IContextPlane? context = null) : IProvisioningApplier
{
    /// <inheritdoc />
    public async ValueTask<int?> ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct)
    {
        var by = WorkspaceSaga.SystemPrincipal(workspace, "provisioning");
        switch (target)
        {
            case ProvisioningTargets.Gateway:
                if (await models.GetSettingsAsync(by, ct) is { } existing)
                {
                    return existing.Version;
                }

                try
                {
                    return (await models.UpdateSettingsAsync(by, new ModelSettings(), expectedVersion: 0, ct)).Version;
                }
                catch (PlaneConflictException)
                {
                    // Written meanwhile, by another pass: the document is there.
                    return (await models.GetSettingsAsync(by, ct))?.Version;
                }

            case ProvisioningTargets.Agents:
                await agents.EnsureTenantAsync(by, ct);
                return (await agents.GetTenantSettingsAsync(by, ct)).Version;

            case not null when ProvisioningTargets.ContextBinding(target) is { } binding:
                // The workspace's tenant in a binding's Prism-RAG, made if it is not there, with its limits replaced (L06, sections 5 and 6; T10.1).
                // Without the context plane the row fails with studio.context.not_installed and waits, as a stopped component's would.
                await (context ?? NullContextPlane.Instance).EnsureTenantAsync(by, binding, Desired.Context(), ct);
                return null;

            default:
                return null;
        }
    }
}

/// <summary>Runs the saga (L06, section 6; L11, section 3): the jobs <c>workspace-saga</c> as they come, and every 30 seconds, under the lease
/// <c>projection-retry</c>, a pass over every workspace with a running operation or a row that is due, so that a job lost between a commit and its
/// enqueueing, or a component that was down, is caught up.</summary>
public sealed partial class WorkspaceSagaService(IJobQueue jobs, ILeaseStore leases, WorkspaceSaga saga, TimeProvider time, ILogger<WorkspaceSagaService> logger)
    : BackgroundService
{
    /// <summary>The lease of the periodic pass.</summary>
    public const string Lease = "projection-retry";

    /// <summary>How often the periodic pass runs.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromSeconds(30);

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastSweep = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                if (time.GetUtcNow() - lastSweep >= SweepEvery)
                {
                    lastSweep = time.GetUtcNow();
                    if (await leases.TryAcquireAsync(Lease, _worker, SweepEvery * 2, stoppingToken))
                    {
                        await SweepAsync(stoppingToken);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }

    /// <summary>Leases and carries out a batch of jobs; the number taken.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(WorkspaceLifecycle.Queue, _worker, 4, TimeSpan.FromMinutes(2), ct);
        foreach (var job in leased)
        {
            try
            {
                var workspace = new WorkspaceId(job.Payload.GetProperty("workspace").GetString()!);
                var outcome = await saga.AdvanceAsync(workspace, ct);
                if (outcome.Done)
                {
                    await jobs.CompleteAsync(job.Id, _worker, ct);
                }
                else
                {
                    await jobs.FailAsync(job.Id, _worker, outcome.RetryAt ?? (time.GetUtcNow() + SweepEvery), ct);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow() + SweepEvery, CancellationToken.None);
            }
        }

        return leased.Count;
    }

    /// <summary>Advances every workspace that has something due; the number advanced.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var due = await saga.DueAsync(100, ct);
        foreach (var workspace in due)
        {
            try
            {
                await saga.AdvanceAsync(workspace, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }
        }

        return due.Count;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the workspace saga failed ({Error}); it is retried.")]
    private static partial void LogFailed(ILogger logger, string error);
}

/// <summary>The lifecycle routes (L09, section 3.8): where a workspace stands in the components, and its deletion by its owner. Creation by a person
/// arrives with the workspace routes (T4.2), suspension with the operator's (T4.2).</summary>
public sealed class LifecycleEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var provisioning = endpoints.MapWorkspaceGroup("provisioning", "Workspaces");
        provisioning.MapGet("/", async (WorkspaceLifecycle lifecycle, IWorkspaceContext context, CancellationToken ct) =>
                context.Principal is null ? StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to read the workspace.").ToProblem()
                : await lifecycle.GetAsync(context.RequireWorkspace(), ct) is { } view ? Results.Ok(view)
                : StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace.").ToProblem())
            .WithName("GetProvisioning").WithSummary("Where the workspace stands in each component, and its latest operation.")
            .Produces<ProvisioningView>().ProducesProblem(StatusCodes.Status404NotFound);

        var workspace = endpoints.MapWorkspaceGroup(string.Empty, "Workspaces");
        workspace.MapDelete("/", async (WorkspaceLifecycle lifecycle, IWorkspaceContext context, Infrastructure.Audit.IStudioAuditor audit, TimeProvider time, CancellationToken ct) =>
            {
                if (context.Principal is not { } principal || !context.Holds(Permission.DeleteWorkspace))
                {
                    return StudioErrors.Create(StudioErrors.AuthForbidden, "Only the owner deletes the workspace.").ToProblem();
                }

                var deleted = await lifecycle.DeleteAsync(principal.Workspace, principal.Subject, ct);
                if (deleted.IsSuccess)
                {
                    // The request is recorded at once; the saga's closing record says what each component reported (T4.8).
                    var (kind, id) = Infrastructure.Audit.AuditActors.Of(principal);
                    await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.workspace.deleted", "workspace", principal.Workspace.Value, "requested", time.GetUtcNow())
                    {
                        Details = new Dictionary<string, string> { ["operation"] = deleted.Value.Id.ToString() },
                    }, ct);
                }

                return deleted.IsSuccess
                    ? Results.Accepted($"/api/v1/workspaces/{principal.Workspace.Value}/provisioning", deleted.Value)
                    : deleted.Error!.ToProblem();
            })
            .WithName("DeleteWorkspace").WithSummary("Deletes the workspace in Studio and in every component, as an operation to follow.")
            .Produces<WorkspaceOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
    }
}

