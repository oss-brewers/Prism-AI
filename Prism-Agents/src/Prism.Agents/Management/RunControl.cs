using System.Security.Claims;
using System.Text.Json;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Management;

/// <summary>The run controls a caller reaches (design 04, section 11; SEC-10). Each finds the run in the caller's tenant, demands its
/// permission, refuses an operation on a run that has ended with <c>run.already_ended</c>, and then calls the run host, which refuses what the
/// run's status does not admit and takes a repeated operation as a no-op:
/// <list type="table">
/// <listheader><term>Operation</term><description>Pending, running, waiting or suspended · ended</description></listheader>
/// <item><term>Cancel</term><description>Allowed (a second is a no-op) · <c>run.already_ended</c></description></item>
/// <item><term>Suspend</term><description>Allowed, at the next step (a second is a no-op) · <c>run.already_ended</c></description></item>
/// <item><term>Resume</term><description>Allowed when suspended, or a suspension is requested; otherwise <c>run.not_suspended</c> · <c>run.already_ended</c></description></item>
/// <item><term>Decide, answer, propose</term><description>Allowed while the run waits for that request of that kind (a second answer is a no-op);
/// otherwise <c>run.not_waiting</c> · <c>run.already_ended</c></description></item>
/// </list>
/// A decision or an answer is recorded as the caller's (<see cref="TenantAdministration.Actor"/>), not as the name the request carries.</summary>
internal sealed class RunControl(CallerAccess access, IRunStore runs, IStepJournal journal, IRunHost host, IAgentCatalog catalog, TimeProvider time,
    IAuditWriter? audit = null) : IRunControl
{
    public async ValueTask<Approvals.ApprovalRequestSpec?> GetApprovalRequestAsync(ClaimsPrincipal caller, RunId run, string requestId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);

        // Built from the journal at this moment (WP-4.6): the terms screening wrote with the call, and its arguments under the caller's content
        // permission. Nothing of it is read from, or copied into, the run host.
        if (Approvals.ApprovalRequests.Parse(run, requestId) is not { } named
            || (await journal.ReadAsync(record.Tenant, run, named.Step, ct)).Step?.Calls.FirstOrDefault(c => string.Equals(c.CallId, named.CallId, StringComparison.Ordinal)) is not { } call)
        {
            return null;
        }

        var content = await access.Gate.IsGrantedAsync(caller, record.Tenant, Permissions.RunsReadContent, ResourceRef.Run(run), ct);
        return Approvals.ApprovalRequests.Build(record, call, content);
    }

    public async ValueTask<string> ProposeArgumentsAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement arguments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);
        var pending = await WaitingAsync(record, requestId, PendingRequestKind.Approval, ct);
        // A proposal is kept whatever the rule says of edits: the decision that would apply it is refused where the rule allows none.
        return await ProposeAsync(record, pending.Tool, requestId, arguments, ct);
    }

    public async ValueTask DecideAsync(ClaimsPrincipal caller, RunId run, string requestId, ApprovalOutcome outcome, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(outcome);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);
        await KindAsync(record, requestId, PendingRequestKind.Approval, ct);
        var decided = outcome with { DecidedBy = TenantAdministration.Actor(caller) };

        // The caller's groups, from its role claims, against which a host that enforces the approver rules matches group:<name> (WP-4.11).
        var groups = Approvals.ApprovalQueue.Groups(caller);
        var call = await CallAsync(record, requestId, ct);
        if (call is { Decision: not null })
        {
            // The first decision is journalled: a second, whoever makes it, is refused (WP-4.7).
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyAnswered,
                $"The request '{requestId}' of the run '{run}' was decided by {call.DecidedBy} ({call.Decision.Value.ToString().ToLowerInvariant()})."));
        }

        // Who may decide (WP-4.8): the approver rules that screening wrote with the call, checked before the host is called, so that a refusal
        // changes nothing on either host. The host checks again what only it knows: whether the request has escalated, and the quorum.
        var edited = decided.Decision == ApprovalDecision.Approved && decided.EditedArguments is not null;
        if (call?.Approval is { } terms && Approvals.ApproverCheck.Refusal(terms.Approvers, escalated: true, decided.DecidedBy, groups, record.User?.ToString(), edited) is { } refusal)
        {
            await RefusedAsync(record, requestId, decided.DecidedBy, refusal, ct);
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused, $"The decision on the request '{requestId}' is refused: {refusal}"));
        }

        // An approval with an edit: the arguments are validated against the tool's schema and kept in the journal first, where the host's
        // decision names them by their hash (design 08, section 4.2).
        if (edited)
        {
            await ProposeAsync(record, call?.Tool, requestId, decided.EditedArguments!.Value, ct);
        }

        await host.AnswerAsync(record.Tenant, run, new RequestAnswer(requestId, decided, null, decided.DecidedBy, time.GetUtcNow()) { DeciderGroups = groups }, ct);
    }

    public async ValueTask AnswerAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement answer, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);

        // The run's own user may answer its questions; anyone else needs runs.answer (design 08, section 4.6; WP-4.10).
        var (tenant, found) = await access.FindAsync(caller, run, ct);
        var record = found ?? throw CallerAccess.NotFound(run);
        var actor = TenantAdministration.Actor(caller);
        if (record.User is not { } user || !string.Equals(user.ToString(), actor, StringComparison.Ordinal))
        {
            await access.Gate.DemandAsync(caller, tenant, Permissions.RunsAnswer, ResourceRef.Run(run), ct);
        }

        await KindAsync(record, requestId, PendingRequestKind.Input, ct);
        if (await CallAsync(record, requestId, ct) is { } call)
        {
            if (call.IsSettled)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyAnswered, $"The question '{requestId}' of the run '{run}' has been answered."));
            }

            // The answer must match the schema the question gave, if any.
            if ((call.EffectiveArguments ?? call.Arguments) is { ValueKind: JsonValueKind.Object } arguments && arguments.TryGetProperty("answer_schema", out var schema)
                && schema.ValueKind == JsonValueKind.Object && JsonSchemaChecker.Check(schema, answer) is { Count: > 0 } faults)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ToolArgumentsInvalid,
                    $"The answer to the question '{requestId}' does not match the schema the question gave: {string.Join("; ", faults)}"));
            }
        }

        await host.AnswerAsync(record.Tenant, run, new RequestAnswer(requestId, null, answer.Clone(), actor, time.GetUtcNow()), ct);
    }

    // The call a request names, as the journal holds it; null for a request that names no call of the run, such as a host's own.
    private async ValueTask<ToolCallView?> CallAsync(RunRecord record, string requestId, CancellationToken ct) =>
        Approvals.ApprovalRequests.Parse(record.Id, requestId) is { } named
            ? (await journal.ReadAsync(record.Tenant, record.Id, named.Step, ct)).Step?.Calls.FirstOrDefault(c => string.Equals(c.CallId, named.CallId, StringComparison.Ordinal))
            : null;

    // Validates proposed arguments against the tool's schema, as screening would, and keeps them with the call in the journal (WP-4.7).
    private async ValueTask<string> ProposeAsync(RunRecord record, string? tool, string requestId, JsonElement arguments, CancellationToken ct)
    {
        if (await SchemaAsync(record, tool, ct) is { } schema && JsonSchemaChecker.Check(schema, arguments) is { Count: > 0 } faults)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ToolArgumentsInvalid,
                $"The arguments proposed for the request '{requestId}' of the tool '{tool}' do not match its schema: {string.Join("; ", faults)}"));
        }

        var sha256 = Approvals.ApprovalArguments.Sha256(arguments);
        if (Approvals.ApprovalRequests.Parse(record.Id, requestId) is { } named)
        {
            await journal.RecordProposedArgumentsAsync(record.Tenant, record.Id, named.Step, named.CallId, arguments, sha256, ct);
        }

        return sha256;
    }

    // approval.decision_refused (design 09, section 8.1; WP-4.8): a decision the approver rules do not admit, refused before the host saw it.
    private async ValueTask RefusedAsync(RunRecord record, string requestId, string decider, string refusal, CancellationToken ct)
    {
        if (audit is null)
        {
            return;
        }

        await audit.WriteAsync(record.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.User,
            ActorId = decider,
            Action = AuditActions.ApprovalDecisionRefused,
            TargetKind = "approval",
            TargetId = requestId,
            Outcome = AuditOutcomes.Denied,
            Run = record.Id,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = refusal },
            At = time.GetUtcNow(),
        }, ct);
    }

    public async ValueTask CancelAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct)
    {
        var record = Live(await access.DemandAsync(caller, run, Permissions.RunsCancel, ct));
        try
        {
            await host.CancelAsync(record.Tenant, run, reason, ct);
        }
        catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunNotFound)
        {
            // The record says the run is in flight and its host does not hold it: the host has lost it (design 08, section 2). The cancellation
            // ends the record, which nothing else would.
            await new RunEnder(runs, journal, time).EndAsync(record.Tenant, run, new RunCompletion
            {
                Status = RunStatus.Cancelled,
                Reason = RunEndReason.Cancelled,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, reason is null ? "The run was cancelled." : $"The run was cancelled: {reason}"),
            }, null, ct);
        }

        await AuditAsync(caller, record, AuditActions.RunCancel, ct);
    }

    public async ValueTask SuspendAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct)
    {
        var record = Live(await access.DemandAsync(caller, run, Permissions.RunsSuspend, ct));
        RequireSuspend();
        await host.SuspendAsync(record.Tenant, run, reason, ct);
        await AuditAsync(caller, record, AuditActions.RunSuspend, ct);
    }

    public async ValueTask ResumeAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct)
    {
        var record = Live(await access.DemandAsync(caller, run, Permissions.RunsSuspend, ct));
        RequireSuspend();
        await host.ResumeAsync(record.Tenant, run, reason, ct);
        await AuditAsync(caller, record, AuditActions.RunResume, ct);
    }

    public async ValueTask<RunFile?> OpenFileAsync(ClaimsPrincipal caller, RunId run, FileId file, CancellationToken ct)
    {
        // The store isolates tenants, not users (WP-8.8's note): the content permission on the run first, and then only a file of that run.
        var record = await access.DemandAsync(caller, run, Permissions.RunsReadContent, ct);
        var files = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IFileStore>(access.Services);
        if (await files.GetAsync(record.Tenant, file, ct) is not { } stored || stored.Run != run)
        {
            return null;
        }

        try
        {
            return new RunFile(stored, await files.OpenReadAsync(record.Tenant, file, ct));
        }
        catch (FileNotFoundException)
        {
            // Deleted between the record and the content.
            return null;
        }
    }

    // Run control is audited by the operation that a caller asked for, once the host has taken it (design 09, section 8.1). The reason is the
    // caller's own text, which the record does not keep (SEC-13).
    private async ValueTask AuditAsync(ClaimsPrincipal caller, RunRecord record, string action, CancellationToken ct)
    {
        if (audit is null)
        {
            return;
        }

        await audit.WriteAsync(record.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.User,
            ActorId = TenantAdministration.Actor(caller),
            Action = action,
            TargetKind = "run",
            TargetId = record.Id.Value,
            Outcome = AuditOutcomes.Succeeded,
            Run = record.Id,
            At = time.GetUtcNow(),
        }, ct);
    }

    private void RequireSuspend()
    {
        if (!host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.OperatorSuspend))
        {
            throw new CapabilityNotSupportedException(nameof(RunHostCapabilities.OperatorSuspend), $"The run host '{host.Descriptor.Id}' cannot suspend a run.");
        }
    }

    // A run whose record has ended has ended: a terminal status is never left.
    private static RunRecord Live(RunRecord record) => record.IsTerminal
        ? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyEnded, $"The run '{record.Id}' has ended ({record.Status})."))
        : record;

    // The request the run waits for, of the kind the operation answers.
    private async ValueTask<PendingRequest> WaitingAsync(RunRecord record, string requestId, PendingRequestKind kind, CancellationToken ct)
    {
        Live(record);
        var state = await host.GetStateAsync(record.Tenant, record.Id, ct);
        return state?.Pending.FirstOrDefault(p => p.Kind == kind && string.Equals(p.RequestId, requestId, StringComparison.Ordinal))
            ?? throw NotWaiting(record, requestId, kind);
    }

    // A decision on a question, or an answer to an approval, is refused; whether the run waits for the request at all is the host's to say, which
    // takes a second answer to the same request as a no-op.
    private async ValueTask KindAsync(RunRecord record, string requestId, PendingRequestKind kind, CancellationToken ct)
    {
        Live(record);
        var state = await host.GetStateAsync(record.Tenant, record.Id, ct);
        if (state?.Pending.Any(p => p.Kind != kind && string.Equals(p.RequestId, requestId, StringComparison.Ordinal)) == true)
        {
            throw NotWaiting(record, requestId, kind);
        }
    }

    private static AgentException NotWaiting(RunRecord record, string requestId, PendingRequestKind kind) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotWaiting,
            $"The run '{record.Id}' does not wait for {(kind == PendingRequestKind.Approval ? "a decision on" : "an answer to")} the request '{requestId}'."));

    private async ValueTask<JsonElement?> SchemaAsync(RunRecord record, string? tool, CancellationToken ct)
    {
        var name = record.ActiveAgent ?? record.AgentName;
        var version = string.Equals(name, record.AgentName, StringComparison.Ordinal) ? record.AgentVersion : record.ActiveAgentVersion;
        var agent = await catalog.FindAsync(name, version, record.Tenant, ct);
        return agent?.Definition.Tools.FirstOrDefault(t => string.Equals(t.Name, tool, StringComparison.Ordinal))?.Descriptor.ParameterSchema;
    }
}
