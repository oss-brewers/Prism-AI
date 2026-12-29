using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// The quotas a run is admitted against (FR-ADM-007): the workspace's concurrent runs and tokens a month, through the
/// Platform module's quota service. A child run is admitted with its parent.
/// </summary>
internal sealed class QuotaRunAdmission(IQuotaService quotas) : IRunQuota
{
    public async ValueTask<string?> RefusalAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ParentRun is not null)
        {
            return null;
        }

        var admitted = await quotas.AdmitAsync(request.Workspace, QuotaAdmissionPoint.RunStart, null, cancellationToken).ConfigureAwait(false);
        return admitted.IsFailure ? admitted.Error.Message : null;
    }
}

/// <summary>Measures the runs of a workspace queued or running, child runs not counted, for its quota of concurrent runs.</summary>
internal sealed class ConcurrentRunMeasure(IServiceScopeFactory scopes) : IQuotaMeasure
{
    public IReadOnlyCollection<QuotaKind> Kinds { get; } = [QuotaKind.ConcurrentRuns];

    public async Task<long> MeasureAsync(WorkspaceId workspace, QuotaKind kind, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IRunQueries>().CountActiveAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The workspaces with agents, deleted ones too: those that may have runs, sessions or deleted agents to purge.</summary>
internal static class AgentWorkspaces
{
    public static async Task<IReadOnlyList<WorkspaceId>> ListAsync(IServiceScopeFactory scopes, SystemScope system, string reason, CancellationToken cancellationToken)
    {
        using (system.Begin(reason))
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AgentsDbContext>().Agents.AcrossWorkspaces()
                .Select(agent => agent.WorkspaceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The retention of agent runs (FR-AGT-050, FR-ADM-012): a workspace's finished agent runs, with their events, older than its period.</summary>
internal sealed class AgentRunHistoryPurger(IServiceScopeFactory scopes, SystemScope system) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.RunHistory;

    public string Name => "agents.run_history";

    public Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        AgentWorkspaces.ListAsync(scopes, system, "agent run retention: the workspaces with agents", cancellationToken);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IRunQueries>();
        var removed = 0;
        while (await queries.DeleteFinishedOfWorkspaceAsync(PrismRag.Abstractions.Agents.RunKind.Agent, before, 500, cancellationToken).ConfigureAwait(false) is { Count: > 0 } deleted)
        {
            removed += deleted.Count;
        }

        return removed;
    }
}

/// <summary>The retention of agent sessions (FR-ADM-012): a workspace's sessions, with their messages, whose last activity is older than its period.</summary>
internal sealed class AgentSessionPurger(IServiceScopeFactory scopes, SystemScope system) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.Conversations;

    public string Name => "agents.sessions";

    public Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        AgentWorkspaces.ListAsync(scopes, system, "agent session retention: the workspaces with agents", cancellationToken);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AgentsDbContext>().Sessions
            .Where(session => session.UpdatedAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Removes deleted agents and sessions for good once a workspace's period for deleted resources is over (design document
/// 02, section 11): an agent with its versions, sessions, webhooks and schedules, which the database removes with it.
/// </summary>
internal sealed class DeletedAgentPurger(IServiceScopeFactory scopes, SystemScope system) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.SoftDeleted;

    public string Name => "agents.deleted";

    public Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        AgentWorkspaces.ListAsync(scopes, system, "deleted agent retention: the workspaces with agents", cancellationToken);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
        var sessions = await context.Sessions.Where(session => session.DeletedAt != null && session.DeletedAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var agents = await context.Agents.Where(agent => agent.DeletedAt != null && agent.DeletedAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return sessions + agents;
    }
}

/// <summary>
/// The agents of a workspace export (NFR-PRIV-004): each agent that is not deleted as its export document (FR-AGT-005),
/// at <c>agents/{agentId}.json</c>. An export names models, datasets, tools and credentials and holds no secret.
/// </summary>
internal sealed class AgentExportContributor(AgentsDbContext context, IDispatcher dispatcher) : IWorkspaceExportContributor
{
    public string Section => "agents";

    public async Task<int> ExportAsync(WorkspaceId workspace, IWorkspaceExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var agents = await context.Agents.AsNoTracking().Live().OrderBy(agent => agent.CreatedAt).Select(agent => agent.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var written = 0;
        foreach (var agent in agents)
        {
            var exported = await dispatcher.QueryAsync(new ExportAgentQuery(workspace, agent), cancellationToken).ConfigureAwait(false);
            if (exported.IsSuccess)
            {
                await writer.WriteJsonAsync($"agents/{agent}.json", exported.Value, cancellationToken).ConfigureAwait(false);
                written++;
            }
        }

        return written;
    }
}
