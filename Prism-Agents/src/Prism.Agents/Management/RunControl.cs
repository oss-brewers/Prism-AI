using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
internal sealed class RunControl(CallerAccess access, IRunStore runs, IStepJournal journal, IRunHost host, IAgentCatalog catalog, TimeProvider time) : IRunControl
{
    public async ValueTask<PendingRequest?> GetApprovalRequestAsync(ClaimsPrincipal caller, RunId run, string requestId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);
        return (await host.GetStateAsync(record.Tenant, run, ct))?.Pending
            .FirstOrDefault(p => p.Kind == PendingRequestKind.Approval && string.Equals(p.RequestId, requestId, StringComparison.Ordinal));
    }

    public async ValueTask<string> ProposeArgumentsAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement arguments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);
        var pending = await WaitingAsync(record, requestId, PendingRequestKind.Approval, ct);
        if (await SchemaAsync(record, pending, ct) is { } schema && JsonSchemaChecker.Check(schema, arguments) is { Count: > 0 } faults)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ToolArgumentsInvalid,
                $"The arguments proposed for the call '{pending.CallId}' of the tool '{pending.Tool}' do not match its schema: {string.Join("; ", faults)}"));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Write(arguments))));
    }

    public async ValueTask DecideAsync(ClaimsPrincipal caller, RunId run, string requestId, ApprovalOutcome outcome, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(outcome);
        var record = await access.DemandAsync(caller, run, Permissions.ApprovalsDecide, ct);
        await KindAsync(record, requestId, PendingRequestKind.Approval, ct);
        var decided = outcome with { DecidedBy = TenantAdministration.Actor(caller) };
        await host.AnswerAsync(record.Tenant, run, new RequestAnswer(requestId, decided, null, decided.DecidedBy, time.GetUtcNow()), ct);
    }

    public async ValueTask AnswerAsync(ClaimsPrincipal caller, RunId run, string requestId, JsonElement answer, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var record = await access.DemandAsync(caller, run, Permissions.RunsAnswer, ct);
        await KindAsync(record, requestId, PendingRequestKind.Input, ct);
        await host.AnswerAsync(record.Tenant, run, new RequestAnswer(requestId, null, answer.Clone(), TenantAdministration.Actor(caller), time.GetUtcNow()), ct);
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
    }

    public async ValueTask SuspendAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct)
    {
        var record = Live(await access.DemandAsync(caller, run, Permissions.RunsSuspend, ct));
        RequireSuspend();
        await host.SuspendAsync(record.Tenant, run, reason, ct);
    }

    public async ValueTask ResumeAsync(ClaimsPrincipal caller, RunId run, string? reason, CancellationToken ct)
    {
        var record = Live(await access.DemandAsync(caller, run, Permissions.RunsSuspend, ct));
        RequireSuspend();
        await host.ResumeAsync(record.Tenant, run, reason, ct);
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

    private async ValueTask<JsonElement?> SchemaAsync(RunRecord record, PendingRequest pending, CancellationToken ct)
    {
        var name = record.ActiveAgent ?? record.AgentName;
        var version = string.Equals(name, record.AgentName, StringComparison.Ordinal) ? record.AgentVersion : null;
        var agent = await catalog.FindAsync(name, version, record.Tenant, ct);
        return agent?.Definition.Tools.FirstOrDefault(t => string.Equals(t.Name, pending.Tool, StringComparison.Ordinal))?.Descriptor.ParameterSchema;
    }
}
