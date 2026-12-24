using System.Security.Claims;
using System.Text.Json;
using Prism.Agents.Hosting;

namespace Prism.Agents;

/// <summary>What a caller outside the host's own code may ask of a run (design 04, section 11; AGT-13, SEC-10). Each member resolves the tenant
/// from the caller, answers <c>run.not_found</c> for a run of another tenant as for one that does not exist, checks its permission and audits
/// a refusal (<c>authorization.refused</c>), and only then calls the run host: <c>approvals.decide</c> for the three approval members,
/// <c>runs.answer</c>, <c>runs.cancel</c>, and <c>runs.suspend</c> for suspend and resume. An operation on a run that has ended is refused
/// with <c>run.already_ended</c>; one that the run's status does not admit, with the host's conflict (<c>run.not_waiting</c>,
/// <c>run.not_suspended</c>); one that was already taken (a second cancellation, suspension or answer) changes nothing.</summary>
/// <remarks>Opening a run's file joined with the server package (WP-8.4); deleting a run or a session is <c>ITenantAdministration</c>'s
/// (WP-3.10).</remarks>
public interface IRunControl
{
    /// <summary>What an approver is shown for a call that waits (design 08, section 4.1; HIL-6): built from the journal at this moment, so that it
    /// is the same after a restart, with the arguments read under the caller's content permission. A caller without <c>runs.read_content</c>
    /// receives it with the arguments left out (<see cref="Approvals.ApprovalRequestSpec.ArgumentsWithheld"/>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="requestId">The request, from <c>approval.requested</c>.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The request, or null when the run has no call that waits under it.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>approvals.decide</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    ValueTask<Approvals.ApprovalRequestSpec?> GetApprovalRequestAsync(ClaimsPrincipal caller, RunId run, string requestId, CancellationToken ct);

    /// <summary>An approver's edit of the arguments of a call that waits (design 08, section 4.2): checked against the tool's schema, and
    /// returned as the SHA-256 of its canonical JSON, which a decision through a host's approval queue carries in place of the arguments.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="requestId">The request.</param>
    /// <param name="arguments">The arguments the call should run with.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The hash, in lower-case hexadecimal.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>approvals.decide</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>; <c>run.not_waiting</c>; <c>tool.arguments_invalid</c>.</exception>
    ValueTask<string> ProposeArgumentsAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement arguments, CancellationToken ct);

    /// <summary>Decides a tool call that waits for approval. The decision is recorded as the caller's, whatever
    /// <see cref="ApprovalOutcome.DecidedBy"/> says, with the groups of the caller's role claims for a host that enforces the approver rules;
    /// a decision those rules refuse is <c>approval.decision_refused</c>, and is audited.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="requestId">The request.</param>
    /// <param name="outcome">The decision.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the decision is taken.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>approvals.decide</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>; <c>run.not_waiting</c>; <c>approval.decision_refused</c>.</exception>
    ValueTask DecideAsync(ClaimsPrincipal caller, RunId run, string requestId, ApprovalOutcome outcome, CancellationToken ct);

    /// <summary>Answers a question that the run asked, as the caller.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="requestId">The request, from <c>input.requested</c>.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the answer is taken.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.answer</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>; <c>run.not_waiting</c>.</exception>
    ValueTask AnswerAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement answer, CancellationToken ct);

    /// <summary>Cancels a run; the run ends with <see cref="Runs.RunEndReason.Cancelled"/>.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call; not the cancellation.</param>
    /// <returns>A task that completes when the cancellation is taken.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.cancel</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>.</exception>
    ValueTask CancelAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);

    /// <summary>Suspends a run: the step in flight finishes, and the run starts no other until it is resumed.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the suspension is taken.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.suspend</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>.</exception>
    /// <exception cref="CapabilityNotSupportedException">The run host cannot suspend a run.</exception>
    ValueTask SuspendAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);

    /// <summary>Resumes a suspended run.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the run is resumed.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.suspend</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>; <c>run.not_suspended</c>.</exception>
    ValueTask ResumeAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct);

    /// <summary>Opens a file that the run received or produced (design 04, section 11; ART-4), as a stream whose SHA-256 is verified as it is
    /// read. The file store isolates tenants, not users: the caller needs <c>runs.read_content</c> on the run, and a file of another run of the
    /// tenant is not the run's.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="run">The run.</param>
    /// <param name="file">The file.</param>
    /// <param name="ct">Cancels the open.</param>
    /// <returns>The file's record and its content, or null when the run has no such file.</returns>
    /// <exception cref="PermissionDeniedException">The caller lacks <c>runs.read_content</c>.</exception>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    ValueTask<Storage.RunFile?> OpenFileAsync(ClaimsPrincipal caller, RunId run, FileId file, CancellationToken ct);
}
