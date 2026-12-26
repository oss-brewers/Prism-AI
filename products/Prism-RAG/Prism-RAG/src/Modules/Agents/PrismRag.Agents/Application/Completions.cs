using PrismRag.Abstractions.Access;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Endpoints;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// Published agents behind the OpenAI-compatible API (FR-API-010, WP-6.12). A run is started as the run routes start
/// one: the caller's, in a session of theirs, of the published version; the caller needs to see the agent, and a key
/// the scope <c>agents:run</c>. An agent with no published version is answered as one that is not there.
/// </summary>
internal sealed class AgentCompletions(AgentsDbContext context, AgentRuns runs, IWorkspaceContext workspace, IPermissionService permissions) : IAgentCompletions
{
    public async Task<IReadOnlyList<RunnableAgentDto>> ListAsync(CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current
            || await permissions.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(current), AgentsEndpointModule.ReadScope, cancellationToken).ConfigureAwait(false) != PermissionDecision.Allow)
        {
            return [];
        }

        return await (await AgentGrants.ReadableAsync(permissions, context.Agents.Live().AsNoTracking(), cancellationToken).ConfigureAwait(false)).Where(agent => agent.PublishedVersion != null)
            .OrderBy(agent => agent.Name).ThenBy(agent => agent.Id)
            .Select(agent => new RunnableAgentDto(agent.Id, agent.Name, agent.CreatedAt) { Description = agent.Description })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<AgentCompletionRun>> StartAsync(AgentId agent, string query, Guid? session, CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current)
        {
            return Agents.NotFound;
        }

        var found = await context.Agents.Live().AsNoTracking().Where(candidate => candidate.Id == agent)
            .Select(candidate => new { candidate.WorkspaceId, candidate.OwnerUserId, candidate.SharingScope, candidate.PublishedVersion })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return Agents.NotFound;
        }

        var resource = new ResourceRef(found.WorkspaceId, AgentsResources.Agent, agent.ToString(), found.OwnerUserId, found.SharingScope);
        switch (await permissions.DecideAsync(Permission.Read, resource, AgentsEndpointModule.ReadScope, cancellationToken).ConfigureAwait(false))
        {
            case PermissionDecision.DenyNotFound:
                return Agents.NotFound;
            case PermissionDecision.DenyForbidden:
                return Error.Forbidden(PermissionErrorCodes.Forbidden, $"Running an agent needs the key scope {AgentsEndpointModule.ReadScope}.");
        }

        if (found.PublishedVersion is null)
        {
            return Agents.NotFound;
        }

        var started = await runs.StartAsync(current, agent, new StartRunRequest { Query = query, Session = session, Mode = "published" }, cancellationToken).ConfigureAwait(false);
        return started.IsFailure ? started.Error : new AgentCompletionRun(started.Value.Run, started.Value.Session, EventsAsync(started.Value.Events, CancellationToken.None));
    }

    public Task RecordAsync(RunId run, CancellationToken cancellationToken) => runs.RecordAsync(run, cancellationToken);

    private static async IAsyncEnumerable<RunEventDto> EventsAsync(IAsyncEnumerable<RunEvent> events, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var runEvent in events.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return AgentRuns.EventDto(runEvent);
        }
    }
}
