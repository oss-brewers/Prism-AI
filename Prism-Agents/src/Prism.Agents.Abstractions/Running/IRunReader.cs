using System.Security.Claims;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents;

/// <summary>Reads runs for a caller outside the host's own code (design 04, section 11; AGT-13, OBS-6). Every member takes the caller, resolves
/// the tenant from it, and checks a permission through <see cref="Security.IPermissionAuthorizer"/>: <c>runs.read</c> for the record, the
/// steps, the tool calls and the events; <c>runs.read_content</c> besides for their content (the output, the messages, the arguments and
/// results of tool calls). A caller without the content permission reads the metadata with the content left out. A run of another tenant is a
/// run that does not exist, whatever the caller's permissions, and the answer is the same as for one that never existed.</summary>
public interface IRunReader
{
    /// <summary>A run, with its status as the run host, the authority, reports it (ADR-018).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The run, or null when the caller's tenant has no such run.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>.</exception>
    ValueTask<RunRecord?> GetAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);

    /// <summary>The caller's tenant's runs, newest first, in keyset pages of at most 200, filtered by session, status, agent and time. The
    /// status in a list is the record's, which follows the run host by the delay of the projection; <see cref="RunRecord.StatusAt"/> says when
    /// it was last projected.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>.</exception>
    ValueTask<Page<RunRecord>> ListAsync(ClaimsPrincipal caller, RunQuery query, CancellationToken ct);

    /// <summary>Runs of every tenant, newest first, in keyset pages, filtered by tenant, status and agent (design 09, section 5; TEN-14): the one
    /// read across tenants a caller can reach. It needs <c>runs.read_all_tenants</c>, asked in the system scope (<see cref="Tenancy.TenantId.System"/>),
    /// and each use is audited as <c>runs.read_all_tenants</c> in the system chain before anything is read. Content is never in the page.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read_all_tenants</c>.</exception>
    ValueTask<Page<RunRecord>> ListAcrossTenantsAsync(ClaimsPrincipal caller, ManagementRunQuery query, CancellationToken ct);

    /// <summary>The result of a run that has ended, built from its journal.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The result, or null when the caller's tenant has no such run.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_ended</c>: the run has no result yet.</exception>
    ValueTask<RunResult?> GetResultAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);

    /// <summary>The run's steps, in order, each with its model response and its tool calls.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The steps.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    ValueTask<IReadOnlyList<StepRecord>> ReadStepsAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);

    /// <summary>The run's tool calls, in the order of their steps and ordinals.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The calls.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    ValueTask<IReadOnlyList<ToolCallView>> ReadToolCallsAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct);

    /// <summary>Rebuilds what the model was sent at a step, from the journal: the agent version's instructions, the history as the context strategy
    /// left it (the step's request manifest), the context items, the tools offered, the parameters, and the response received (design 11,
    /// section 6; OBS-6). A part that cannot be rebuilt exactly, such as content deleted by retention, content the stores hold redacted, or a
    /// version that is gone, is flagged with its reason and never invented. It needs <c>runs.read_content</c>, and each use is audited
    /// (<c>run.reconstruct</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step's index, from 0.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The reconstruction, or null when the run has no recorded response for the step.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read_content</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    ValueTask<StepReconstruction?> ReconstructStepAsync(ClaimsPrincipal caller, RunId run, int stepIndex, CancellationToken ct);

    /// <summary>The run's events after a sequence, from the run host; with <paramref name="follow"/>, those that follow until the run ends. Text
    /// and reasoning deltas are content, and come only to a caller with <c>runs.read_content</c>.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="afterSequence">The last sequence the caller has; 0 for every event.</param>
    /// <param name="follow">Whether to go on with the events that follow.</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read</c>; thrown at the first enumeration.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; thrown at the first enumeration.</exception>
    IAsyncEnumerable<RunEvent> ReadEventsAsync(ClaimsPrincipal caller, RunId run, long afterSequence, bool follow, CancellationToken ct);
}
