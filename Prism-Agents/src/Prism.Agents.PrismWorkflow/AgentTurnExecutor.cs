using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalDecision = Prism.Agents.Hosting.ApprovalDecision;
using HostOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;
using WorkflowOutcome = Prism.Workflows.Abstractions.ApprovalOutcome;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The turn (design 08, sections 3.3 and 4.2): advances the run by one step through <see cref="IRunStepper"/> and maps the outcome to the
/// next signal. A committed step continues the loop; a step that waits for approvals raises each of them, all before it asks the run to halt once,
/// and the run parks on them, to be delivered the same signal again when every one is settled, when the outcomes become the step's answers; a
/// question goes to the port <c>input</c>; a suspension, the operator's or the step's, suspends the turn's own instance; a run that completed goes
/// to the finish, and one that failed is dead-stopped, its end already written. A failure that another attempt cannot cure ends the run here, so
/// that it is classified once; any other is retried by Prism AI Workflow from the last checkpoint (STA-15).</summary>
internal sealed class AgentTurnExecutor() : HostExecutor<TurnSignal, TurnSignal>(AgentRunWorkflow.TurnId)
{
    /// <summary>Who the run's record names for a decision that nobody made: an expiry (design 08, section 4.2; finding N20).</summary>
    public const string ExpiryDecider = "system:expiry";

    protected override async ValueTask<TurnSignal> ExecuteCoreAsync(TurnSignal input, IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(context);
        var services = Runtime.Services ?? throw new InvalidOperationException("The turn of a run graph runs attached to a host.");
        var graph = services.GetRequiredService<RunGraphServices>();
        var notifier = Runtime.Notify ?? throw new InvalidOperationException("The turn of a run graph runs attached to a host that stores its events.");
        var instance = Runtime.InstanceId;

        RunCursor cursor;
        try
        {
            cursor = graph.Cursors.Read(input.Cursor);
        }
        catch (AgentException refused)
        {
            await EndAsync(graph, input.Cursor, refused.Error, Segment(graph, notifier, []), cancellationToken);
            throw new WorkflowDeadStopException(refused.Error.Message, refused.Error.Code);
        }

        // A cursor names its tenant and run, and the instance it travels in belongs to one run of one tenant: a cursor that names another is a
        // tampered or misrouted checkpoint (T12; WP-9.4, the open half of finding R-8). It is refused as checkpoint.corrupt, and nothing is written
        // to the run it names, which is not this instance's.
        if (await ForeignRunAsync(services, instance, cursor, cancellationToken) is { } foreign)
        {
            graph.Logger.LogWarning("The instance {Instance} carries a cursor of the run {Run}, which is not its run: {Problem}.", instance, cursor.Run, foreign);
            throw new WorkflowDeadStopException($"The checkpoint's cursor does not belong to the instance '{instance}': {foreign}.", AgentErrorCodes.CheckpointCorrupt);
        }

        // An operator's suspension asked for while the previous step ran: the step is committed and checkpointed, and no other starts.
        if (graph.Suspensions.TryTake(instance, out var requested))
        {
            await SuspendSelfAsync(graph, requested ?? "suspended by an operator", cancellationToken);
        }

        // The answers of the step: the user's, delivered on the signal; or, delivered again after a park, the outcomes of the approvals the step
        // raised, once every one of them is settled (design 08, section 4.2, step 5).
        IReadOnlyList<RequestAnswer> answers = input.Kind == TurnSignalKind.Answered && input.InputRequestId is { } question
            ? [new RequestAnswer(question, null, input.Answer, input.AnsweredBy ?? "user", input.AnsweredAt ?? graph.Time.GetUtcNow())]
            : await SettledAsync(services, graph, cursor, cancellationToken);
        while (true)
        {
            StepOutcome outcome;
            try
            {
                outcome = await graph.Stepper.AdvanceAsync(cursor, Segment(graph, notifier, answers), cancellationToken);
            }
            catch (AgentException failure) when (failure is not RunHostRetryableException && !failure.Error.Retryable && !cancellationToken.IsCancellationRequested)
            {
                // Classified once: a failure that another attempt cannot cure ends the run with it (design 08, section 3.7).
                graph.Logger.LogWarning(failure, "Step {Step} of the run {Run} failed with {Code}; the run ends.", cursor.Step, cursor.Run, failure.Error.Code);
                await EndAsync(graph, cursor, failure.Error, Segment(graph, notifier, []), cancellationToken);
                throw new WorkflowDeadStopException(failure.Error.Message, failure.Error.Code);
            }

            switch (outcome)
            {
                case StepOutcome.Continue next:
                    return new TurnSignal(TurnSignalKind.Advance, next.Next, [], null);

                case StepOutcome.Finished { Completion.Status: RunStatus.Completed }:
                    return new TurnSignal(TurnSignalKind.Finished, cursor, [], null);

                case StepOutcome.Finished { Completion.Status: RunStatus.Cancelled } cancelled:
                    await CancelSelfAsync(graph, cancelled.Completion.Error?.Message, cancellationToken);
                    return null!;

                case StepOutcome.Finished failed:
                    // The engine has written the run's end; the instance is over, and no retry can help (design 08, section 3.3).
                    throw new WorkflowDeadStopException(failed.Completion.Error?.Message ?? $"The run ended: {failed.Completion.Reason}.",
                        failed.Completion.Error?.Code ?? failed.Completion.Reason.ToString());

                case StepOutcome.Suspend suspend:
                    await SuspendSelfAsync(graph, suspend.Reason, cancellationToken);
                    return null!;

                case StepOutcome.Wait wait when wait.Requests.FirstOrDefault(r => r.Kind == PendingRequestKind.Input) is { } ask:
                    // A question to the user (WP-4.10): the port input parks the run on it; a step's other requests wait for the next park.
                    return new TurnSignal(TurnSignalKind.Input, wait.Resume, [], ask.RequestId) { Question = ask.Question, ExpiresAt = ask.ExpiresAt };

                case StepOutcome.Wait wait:
                    {
                        var settled = await RaiseAsync(graph, wait, cancellationToken);
                        if (settled is null)
                        {
                            // Parked: every approval of the step is raised, and the run halts once (finding N19). The same signal is delivered
                            // again when the last of them is settled.
                            await context.RequestHaltAsync();
                            return null!;
                        }

                        answers = settled;
                        cursor = wait.Resume;
                        break;
                    }

                case StepOutcome.Superseded superseded:
                    // Another segment committed this step: this one has written nothing since, and gives the run up without advancing it.
                    throw new RunHostRetryableException(AgentErrorCatalogue.Create(AgentErrorCodes.HostLost,
                        $"Step {superseded.Cursor.Step} of the run '{superseded.Cursor.Run}' was committed by another segment."));

                default:
                    throw new InvalidOperationException($"The stepper returned an outcome the run graph does not know: {outcome}.");
            }
        }
    }

    // Why the cursor is not the instance's run, or null when it is: the instance's tenant, and the run it was started for, which the host gives as
    // its idempotency key (PrismWorkflowRunHost.StartAsync), are compared with the cursor's.
    private async ValueTask<string?> ForeignRunAsync(IServiceProvider services, string instance, RunCursor cursor, CancellationToken ct)
    {
        if (Runtime.TenantId is { Length: > 0 } tenant && !string.Equals(tenant, cursor.Tenant.Value, StringComparison.Ordinal))
        {
            return $"the instance is of the tenant '{tenant}', the cursor of '{cursor.Tenant}'";
        }

        var record = await services.GetRequiredService<IInstanceStore>().GetAsync(instance, ct);
        if (record is null)
        {
            return null;
        }

        if (!string.Equals(record.TenantId, cursor.Tenant.Value, StringComparison.Ordinal))
        {
            return $"the instance is of the tenant '{record.TenantId}', the cursor of '{cursor.Tenant}'";
        }

        return record.IdempotencyKey is { } run && !string.Equals(run, cursor.Run.ToString(), StringComparison.Ordinal)
            ? $"the instance runs the run '{run}', the cursor names '{cursor.Run}'"
            : null;
    }

    private WorkflowRunSegment Segment(RunGraphServices graph, INodeNotifier notifier, IReadOnlyList<RequestAnswer> answers)
    {
        var instance = Runtime.InstanceId;
        return new WorkflowRunSegment(graph.HostInstance, () => graph.Suspensions.IsRequested(instance), answers, notifier, Id);
    }

    private static async ValueTask EndAsync(RunGraphServices graph, RunCursor cursor, AgentError error, IRunSegment segment, CancellationToken ct) =>
        await graph.Ends.EndAsync(cursor.Tenant, cursor.Run, new RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.HostFailed, Error = error }, segment, ct);

    // Every approval of the step, raised with its request as the idempotency key, so that a superstep replayed after a failure or a wake gets
    // the approvals it raised before (finding N17). Null while any is pending; otherwise the outcomes, as the step's answers.
    private async ValueTask<IReadOnlyList<RequestAnswer>?> RaiseAsync(RunGraphServices graph, StepOutcome.Wait wait, CancellationToken ct)
    {
        var coordinator = Runtime.Approvals ?? throw new InvalidOperationException("The turn of a run graph runs attached to a host that raises approvals.");
        var record = await graph.Runs.GetAsync(wait.Resume.Tenant, wait.Resume.Run, ct);
        var calls = (await graph.Journal.ReadAsync(wait.Resume.Tenant, wait.Resume.Run, wait.Resume.Step, ct)).Step?.Calls ?? [];
        var store = Runtime.Services!.GetRequiredService<IApprovalStore>();
        var raised = new List<(PendingRequest Request, ApprovalRequest Approval)>();
        var lineage = AgentNodeLineage.Parse(record?.IdempotencyKey);
        for (var i = 0; i < wait.Requests.Count; i++)
        {
            var request = wait.Requests[i];
            var call = calls.FirstOrDefault(c => string.Equals(c.CallId, request.CallId, StringComparison.Ordinal));
            var view = new ApprovalRequestView
            {
                RequestId = request.RequestId,
                Run = wait.Resume.Run.ToString(),
                RootRun = record?.RootRun.ToString(),
                ParentRun = record?.ParentRun?.ToString(),
                Agent = record?.ActiveAgent ?? record?.AgentName ?? string.Empty,
                AgentVersion = record?.AgentVersion,
                Step = request.Step,
                CallId = request.CallId,
                Tool = request.Tool,
                Subject = request.Approval?.Subject ?? (request.Tool is { } tool ? "tool:" + tool : null),
                Rule = request.Approval?.Rule,
                RequestedFor = record?.User?.ToString(),
                Reason = request.Approval?.Reason,
                ExpiresAt = request.Approval?.ExpiresAt,
                ArgumentsSha256 = call?.ArgumentsSha256,
                Ordinal = i,
                WorkflowInstance = lineage?.Instance,
                WorkflowNode = lineage?.Node,
            };
            var subject = view.Subject ?? "tool:" + (request.Tool ?? "unknown");
            if (await store.FindByIdempotencyKeyAsync(Runtime.InstanceId, request.RequestId, ct) is null)
            {
                // approval.requested (WP-4.7), before the raise: a superstep replayed after a failure between the two writes it again rather than
                // never, and one replayed after the raise finds the approval and writes nothing.
                await RequestedAsync(graph, wait.Resume, record, request, subject, ct);
            }

            var approval = await coordinator.RaiseAsync(Runtime.InstanceId, subject, Gate(graph, request.Approval), view, Runtime.CurrentSuperstep,
                new ApprovalRaiseOptions { IdempotencyKey = request.RequestId, RaisedByNode = true, InitiatorId = Principal(record?.User?.ToString()) }, ct);
            raised.Add((request, approval));
        }

        if (raised.Any(r => r.Approval.State == ApprovalState.Pending))
        {
            return null;
        }

        var answers = new List<RequestAnswer>(raised.Count);
        foreach (var (request, approval) in raised)
        {
            var outcome = await coordinator.GetOutcomeAsync(approval.ApprovalId, ct)
                ?? throw new InvalidOperationException($"The approval '{approval.ApprovalId}' of the request '{request.RequestId}' is settled and has no outcome.");
            answers.Add(await AnswerAsync(graph, store, wait.Resume, request.RequestId, approval, outcome, ct));
        }

        return answers;
    }

    // The outcomes of the approvals that this instance raised for the cursor's step, as the step's answers, when every one is settled; none
    // while any is pending, or when the step raised none.
    private async ValueTask<IReadOnlyList<RequestAnswer>> SettledAsync(IServiceProvider services, RunGraphServices graph, RunCursor cursor, CancellationToken ct)
    {
        var raised = (await services.GetRequiredService<IApprovalStore>().ListForInstanceAsync(Runtime.InstanceId, ct))
            .Where(a => a.RaisedByNode)
            .Select(a => (Approval: a, View: PrismWorkflowRunHost.ViewOf(a)))
            .Where(a => a.View is { } view && view.Step == cursor.Step && string.Equals(view.Run, cursor.Run.ToString(), StringComparison.Ordinal))
            .OrderBy(a => a.View!.Ordinal)
            .ToList();
        if (raised.Count == 0 || raised.Any(a => a.Approval.State == ApprovalState.Pending) || Runtime.Approvals is not { } coordinator)
        {
            return [];
        }

        var answers = new List<RequestAnswer>(raised.Count);
        foreach (var (approval, view) in raised)
        {
            if (await coordinator.GetOutcomeAsync(approval.ApprovalId, ct) is { } outcome)
            {
                answers.Add(await AnswerAsync(graph, services.GetRequiredService<IApprovalStore>(), cursor, view!.RequestId, approval, outcome, ct));
            }
        }

        return answers;
    }

    /// <summary>The gate of an approval, from the request's terms (design 08, sections 4.3 and 4.4): its assignees, quorum, expiry and what
    /// happens then, its escalation, the edit and the separation from the requester. The outcome returns to the turn, a rejection included.</summary>
    internal static ApprovalGate Gate(RunGraphServices graph, ApprovalTerms? terms)
    {
        if (terms is null)
        {
            return new ApprovalGate { Mode = ExecutionMode.RequireApproval, Expiry = graph.DefaultExpiry, OnExpiry = ExpiryAction.Reject, OnRejection = RejectionAction.ReturnToNode };
        }

        var rules = terms.Approvers;
        var expiry = terms.ExpiresAt - graph.Time.GetUtcNow();
        return new ApprovalGate
        {
            Mode = ExecutionMode.RequireApproval,
            Reason = terms.Reason,
            Assignees = [.. rules.Assignees.Select(Principal).OfType<string>()],
            RequiredApprovers = Math.Max(1, rules.RequiredApprovers),
            Expiry = expiry > TimeSpan.Zero ? expiry : TimeSpan.FromSeconds(1),
            OnExpiry = rules.EscalationAssignees.Count > 0 ? ExpiryAction.Escalate : rules.OnExpiry switch
            {
                ApprovalExpiryAction.EndRun => ExpiryAction.DeadStop,
                ApprovalExpiryAction.Approve => ExpiryAction.AutoApprove,
                _ => ExpiryAction.Reject,
            },
            EscalationAssignees = [.. rules.EscalationAssignees.Select(Principal).OfType<string>()],
            AllowModification = rules.AllowEdit,
            RequireSegregationOfDuties = rules.SeparateFromRequester,
            OnRejection = RejectionAction.ReturnToNode,
        };
    }

    /// <summary>A settled approval as the step's answer (design 08, section 4.2): a rejection with no decider is the expiry (finding N20); an
    /// approval names every approver of its quorum, as the in-process host does; and an approval with an edit names the edit by its hash
    /// (<see cref="EditReference"/>), which must be the proposal the journal keeps for the call, or the decision is taken as a rejection.</summary>
    internal static async ValueTask<RequestAnswer> AnswerAsync(RunGraphServices graph, IApprovalStore store, RunCursor cursor, string requestId, ApprovalRequest approval,
        WorkflowOutcome outcome, CancellationToken ct)
    {
        var answer = Answer(requestId, outcome, graph.Time.GetUtcNow());
        if (answer.Approval is not { Decision: ApprovalDecision.Approved } approved)
        {
            return answer;
        }

        var deciders = (await store.GetDecisionsAsync(approval.ApprovalId, ct)).Where(d => d.Outcome != ApprovalOutcomeKind.Reject && !d.AutoApproved)
            .Select(d => d.DeciderId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (deciders.Count > 1)
        {
            approved = approved with { DecidedBy = string.Join(",", deciders) };
            answer = answer with { Approval = approved, AnsweredBy = approved.DecidedBy };
        }

        if (string.IsNullOrWhiteSpace(outcome.ModifiedInputJson))
        {
            return answer;
        }

        // The edit is the journal's, named by its hash; the arguments never pass through Prism AI Workflow (design 08, section 4.2).
        var hash = EditReference.Read(outcome.ModifiedInputJson);
        var call = EditReference.Call(cursor.Run, requestId) is { } named
            ? (await graph.Journal.ReadAsync(cursor.Tenant, cursor.Run, named.Step, ct)).Step?.Calls.FirstOrDefault(c => string.Equals(c.CallId, named.CallId, StringComparison.Ordinal))
            : null;
        if (hash is not null && call is { ProposedArguments: { } proposed, ProposedArgumentsSha256: { } stored } && string.Equals(stored, hash, StringComparison.OrdinalIgnoreCase))
        {
            return answer with { Approval = approved with { EditedArguments = proposed.Clone() } };
        }

        return answer with
        {
            Approval = new HostOutcome(ApprovalDecision.Rejected, approved.DecidedBy,
                "The approval named an edit of the arguments that the journal does not keep, so it is taken as a rejection.", null),
        };
    }

    /// <summary>A settled approval as the step's answer, from Prism AI Workflow's outcome alone (design 08, section 4.2): a rejection with no
    /// decider is the expiry (finding N20).</summary>
    internal static RequestAnswer Answer(string requestId, WorkflowOutcome outcome, DateTimeOffset at)
    {
        var decider = string.IsNullOrWhiteSpace(outcome.DeciderId) ? ExpiryDecider : outcome.DeciderId;
        var decision = outcome.State switch
        {
            ApprovalState.Approved => new HostOutcome(ApprovalDecision.Approved, decider, outcome.Reason, null),
            // An expiry, as the in-process host records one (finding N20; WP-4.8): the model reads that the approval expired.
            ApprovalState.Rejected when string.IsNullOrWhiteSpace(outcome.DeciderId) => new HostOutcome(ApprovalDecision.Expired, decider, outcome.Reason ?? "The approval expired.", null),
            ApprovalState.Rejected => new HostOutcome(ApprovalDecision.Rejected, decider, outcome.Reason, null),
            ApprovalState.Expired => new HostOutcome(ApprovalDecision.Expired, decider, outcome.Reason ?? "The approval expired.", null),
            _ => new HostOutcome(ApprovalDecision.Cancelled, decider, outcome.Reason, null),
        };
        return new RequestAnswer(requestId, decision, null, decider, at);
    }

    /// <summary>A principal as Prism AI Workflow compares it: the name without the <c>user:</c> prefix that an approver rule may give it, so that
    /// <c>user:lead</c> and <c>lead</c> are one approver on both hosts (<c>ApproverCheck</c>); a <c>group:</c> assignee is kept as it is.</summary>
    internal static string? Principal(string? name) =>
        name is not null && name.StartsWith("user:", StringComparison.Ordinal) ? name["user:".Length..] : name;

    // approval.requested (design 09, section 8.1; WP-4.7): the agent raised the approval of a call.
    private static async ValueTask RequestedAsync(RunGraphServices graph, RunCursor cursor, RunRecord? record, PendingRequest request, string subject, CancellationToken ct)
    {
        if (graph.Audit is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(cursor.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.Agent,
            ActorId = record?.ActiveAgent ?? record?.AgentName ?? "agent",
            Action = AuditActions.ApprovalRequested,
            TargetKind = "approval",
            TargetId = request.RequestId,
            Outcome = AuditOutcomes.Succeeded,
            Run = cursor.Run,
            Details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["subject"] = subject,
                ["rule"] = request.Approval?.Rule ?? subject,
                ["tool"] = request.Tool ?? string.Empty,
            },
            At = graph.Time.GetUtcNow(),
        }, ct);
    }

    // The turn suspends its own instance as its last act (design 08, section 3.3). Prism AI Workflow suspends by stopping the run in flight, so the
    // turn waits to be stopped; the step before is committed and checkpointed, and the same signal is delivered again on resumption.
    private async ValueTask SuspendSelfAsync(RunGraphServices graph, string reason, CancellationToken ct)
    {
        await graph.Control.SuspendAsync(Runtime.InstanceId, reason, null, Runtime.TenantId, ct);
        await WaitToBeStoppedAsync(ct);
    }

    private async ValueTask CancelSelfAsync(RunGraphServices graph, string? reason, CancellationToken ct)
    {
        if (!ct.IsCancellationRequested)
        {
            await graph.Control.CancelAsync(Runtime.InstanceId, reason ?? "The run was cancelled.", null, Runtime.TenantId, ct);
        }

        await WaitToBeStoppedAsync(ct);
    }

    private static async ValueTask WaitToBeStoppedAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        throw new OperationCanceledException("The run was stopped by its instance's control, which did not reach the turn in time.");
    }
}
