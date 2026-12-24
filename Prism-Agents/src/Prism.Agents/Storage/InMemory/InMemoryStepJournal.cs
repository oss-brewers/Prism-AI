using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using static Prism.Agents.Storage.InMemory.InMemoryStoreState;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The step journal, in memory (design 02, sections 6 and 11): the writes T1 to T5, each atomic and each keyed so that writing it again
/// changes nothing; the step commit is conditional on the run's next step.</summary>
public sealed class InMemoryStepJournal : IStepJournal
{
    private readonly InMemoryStoreState _state;

    internal InMemoryStepJournal(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var entry = _state.Find(tenant)?.Runs.GetValueOrDefault(run);
            return ValueTask.FromResult(new StepJournalView(entry?.Record, entry?.Steps.GetValueOrDefault(stepIndex) is { } step ? Snapshot(step) : null));
        }
    }

    /// <inheritdoc />
    public ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(calls);
        ct.ThrowIfCancellationRequested();

        // What a resumed step needs exactly is kept exact until the step's commit redacts it, unless the lossy resume redacts it now (design 02,
        // section 9; ADR-017). Hashes are of the exact content.
        var content = _state.Content;
        var atOnce = content.RedactsResumeContentAtOnce;
        var storedResponse = atOnce ? content.Redact(tenant, response.Response) : response.Response;
        var storedCalls = calls.Select(c => (Arguments: atOnce ? content.Redact(tenant, c.Arguments) : c.Arguments,
            Effective: atOnce ? content.Redact(tenant, c.EffectiveArguments) : c.EffectiveArguments)).ToList();
        lock (_state.Gate)
        {
            var entry = Run(tenant, run);
            if (entry.Steps.ContainsKey(stepIndex))
            {
                return ValueTask.CompletedTask;
            }

            if (stepIndex != entry.Record.NextStep)
            {
                throw new InvalidOperationException($"The run '{run}' is at step {entry.Record.NextStep}; a response for step {stepIndex} is out of sequence.");
            }

            if (entry.Record.IsTerminal)
            {
                throw new InvalidOperationException($"The run '{run}' has ended; it takes no further step.");
            }

            var duplicate = calls.GroupBy(c => c.CallId, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
            {
                throw new InvalidOperationException($"The response of step {stepIndex} names the call '{duplicate.Key}' twice.");
            }

            var step = new StepEntry(new StepRecord
            {
                Tenant = tenant,
                Run = run,
                Index = stepIndex,
                State = StepState.Responded,
                Response = response with { Response = storedResponse.Clone() },
                ResponseSha256 = Sha256(response.Response),
                Calls = [],
            });
            step.Calls.AddRange(calls.Select((c, i) => new ToolCallView
            {
                Tenant = tenant,
                Run = run,
                Step = stepIndex,
                CallId = c.CallId,
                Ordinal = c.Ordinal,
                Tool = c.Tool,
                Risk = c.Risk,
                Origin = c.Origin,
                Arguments = storedCalls[i].Arguments.Clone(),
                ArgumentsSha256 = Sha256(c.Arguments),
                EffectiveArguments = storedCalls[i].Effective?.Clone(),
                Verdict = c.Verdict,
                VerdictReason = c.VerdictReason,
                ApprovalRef = c.ApprovalRef,
                Approval = c.Approval,
                State = c.Verdict == ToolVerdict.Deny ? ToolCallState.Denied : ToolCallState.Proposed,
            }));
            entry.Steps[stepIndex] = step;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ct.ThrowIfCancellationRequested();
        var atOnce = _state.Content.RedactsResumeContentAtOnce;
        var edits = decisions.Select(d => atOnce ? _state.Content.Redact(tenant, d.EffectiveArguments) : d.EffectiveArguments).ToList();
        lock (_state.Gate)
        {
            var step = Open(tenant, run, stepIndex);
            foreach (var (decision, edit) in decisions.Zip(edits))
            {
                var (index, call) = Call(step, decision.CallId);
                if (call.Verdict != ToolVerdict.Approval)
                {
                    throw new InvalidOperationException($"The call '{call.CallId}' does not wait for a decision; its verdict is {call.Verdict}.");
                }

                if (call.Decision is not null)
                {
                    continue;
                }

                step.Calls[index] = call with
                {
                    Decision = decision.Decision,
                    DecidedBy = decision.DecidedBy,
                    DecisionReason = decision.Reason,
                    // An approver's edit replaces what screening wrote; an approval without one keeps it (design 02, section 4.5).
                    EffectiveArguments = edit?.Clone() ?? call.EffectiveArguments,
                    ArgumentsEditedByApprover = decision.Decision == ToolDecisionKind.Approved && decision.EffectiveArguments is not null,
                    State = decision.Decision == ToolDecisionKind.Approved ? call.State : ToolCallState.Rejected,

                    // A proposal served its decision (WP-4.7): the edit that runs is the effective arguments.
                    ProposedArguments = null,
                    ProposedArgumentsSha256 = null,
                };
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> RecordProposedArgumentsAsync(TenantId tenant, RunId run, int stepIndex, string callId, System.Text.Json.JsonElement arguments, string sha256,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ct.ThrowIfCancellationRequested();

        // Content a resumed step needs, kept as the call's arguments are (design 02, section 9).
        var stored = _state.Content.RedactsResumeContentAtOnce ? _state.Content.Redact(tenant, arguments) : arguments;
        lock (_state.Gate)
        {
            if (_state.Find(tenant)?.Runs.GetValueOrDefault(run)?.Steps.GetValueOrDefault(stepIndex) is not { } step || step.Record.State == StepState.Committed)
            {
                return ValueTask.FromResult(false);
            }

            var index = step.Calls.FindIndex(c => string.Equals(c.CallId, callId, StringComparison.Ordinal));
            if (index < 0 || step.Calls[index] is not { Verdict: ToolVerdict.Approval, Decision: null } call || call.IsSettled)
            {
                return ValueTask.FromResult(false);
            }

            step.Calls[index] = call with { ProposedArguments = stored.Clone(), ProposedArgumentsSha256 = sha256 };
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var step = Open(tenant, run, stepIndex);
            var (index, call) = Call(step, callId);
            Runnable(call);
            var started = call with { State = ToolCallState.Started, Attempts = call.Attempts + 1, StartedAt = startedAt };
            step.Calls[index] = started;
            return ValueTask.FromResult(started.Attempts);
        }
    }

    /// <inheritdoc />
    public ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(audit);
        ct.ThrowIfCancellationRequested();
        var stored = _state.Content.Redact(tenant, result.Result);
        lock (_state.Gate)
        {
            var step = Find(tenant, run, stepIndex);
            var (index, call) = Call(step, callId);
            if (call.State is ToolCallState.Completed or ToolCallState.Failed)
            {
                return ValueTask.CompletedTask;
            }

            Writable(step);
            Runnable(call);
            step.Calls[index] = call with
            {
                State = result.Succeeded ? ToolCallState.Completed : ToolCallState.Failed,
                Attempts = Math.Max(call.Attempts, 1),
                Result = stored?.Clone(),
                ResultSha256 = result.Result is { } value ? Sha256(value) : null,
                ResultFile = result.ResultFile,
                Truncated = result.Truncated,
                ErrorCode = result.ErrorCode,
                StartedAt = call.StartedAt ?? result.CompletedAt,
                CompletedAt = result.CompletedAt,
            };
            InMemoryAuditStore.Append(_state.For(tenant), tenant, audit);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ct.ThrowIfCancellationRequested();
        var content = _state.Content;
        var messages = InMemorySessionStore.Redacted(content, tenant, commit.Messages);
        var state = content.Redact(tenant, commit.SessionState);
        var output = content.Redact(tenant, commit.End?.Output);
        var structured = content.Redact(tenant, commit.End?.StructuredOutput);
        lock (_state.Gate)
        {
            var data = _state.For(tenant);
            var entry = Run(tenant, run);
            var record = entry.Record;
            if (stepIndex < record.NextStep)
            {
                var committedBy = entry.Steps.GetValueOrDefault(stepIndex)?.Record.CommittedBy;
                return ValueTask.FromResult(string.Equals(committedBy, commit.Writer, StringComparison.Ordinal) ? StepCommitResult.AlreadyCommitted : StepCommitResult.Superseded);
            }

            if (stepIndex > record.NextStep)
            {
                throw new InvalidOperationException($"The run '{run}' is at step {record.NextStep}; a commit of step {stepIndex} is out of sequence.");
            }

            if (record.IsTerminal)
            {
                throw new InvalidOperationException($"The run '{run}' has ended; it takes no further step.");
            }

            var step = entry.Steps.GetValueOrDefault(stepIndex)
                ?? throw new InvalidOperationException($"Step {stepIndex} of the run '{run}' has no recorded response; a step is committed after its response (T1).");
            if (step.Calls.FirstOrDefault(c => !c.IsSettled) is { } open)
            {
                throw new InvalidOperationException($"The call '{open.CallId}' of step {stepIndex} has no outcome ({open.State}); a step is committed when every call has one.");
            }

            // The step is done: what a resume needed exactly is replaced by its redacted form, all of it computed before anything changes.
            var swap = content.Redacts && !content.AllowLossyResume;
            var response = swap ? content.Redact(tenant, step.Record.Response.Response) : step.Record.Response.Response;
            var redactedCalls = swap
                ? step.Calls.Select(c => c with { Arguments = content.Redact(tenant, c.Arguments), EffectiveArguments = content.Redact(tenant, c.EffectiveArguments) }).ToList()
                : null;
            step.Record = step.Record with
            {
                State = StepState.Committed,
                CommittedAt = commit.CommittedAt,
                CommittedBy = commit.Writer,
                Response = step.Record.Response with { Response = response },
            };
            if (redactedCalls is not null)
            {
                step.Calls.Clear();
                step.Calls.AddRange(redactedCalls);
            }

            if (data.Sessions.TryGetValue(record.Session, out var session))
            {
                InMemorySessionStore.Append(session, tenant, messages);
                session.Record = session.Record with
                {
                    State = state?.Clone() ?? session.Record.State,
                    ActiveAgent = commit.ActiveAgent ?? session.Record.ActiveAgent,
                    UpdatedAt = commit.CommittedAt > session.Record.UpdatedAt ? commit.CommittedAt : session.Record.UpdatedAt,
                };
            }

            var usage = commit.Usage;
            record = record with
            {
                NextStep = stepIndex + 1,
                StepCount = record.StepCount + 1,
                InputTokens = record.InputTokens + (usage.InputTokens ?? 0),
                OutputTokens = record.OutputTokens + (usage.OutputTokens ?? 0),
                CachedTokens = record.CachedTokens + (usage.CachedTokens ?? 0),
                Cost = usage.Cost is { } cost ? (record.Cost ?? 0) + cost : record.Cost,
                Currency = usage.Currency ?? record.Currency,
                ActiveTime = record.ActiveTime + commit.ActiveTime,
                ActiveAgent = commit.ActiveAgent ?? record.ActiveAgent,
                ActiveAgentVersion = commit.ActiveAgent is null ? record.ActiveAgentVersion : commit.ActiveAgentVersion,
            };
            if (commit.End is { } end)
            {
                record = record with
                {
                    Status = end.Status,
                    StatusAt = commit.CommittedAt,
                    EndReason = end.Reason,
                    Output = output,
                    StructuredOutput = structured?.Clone(),
                    Error = end.Error,
                    FinishedAt = commit.CommittedAt,
                };
            }

            entry.Record = record;
            return ValueTask.FromResult(StepCommitResult.Committed);
        }
    }

    private static StepRecord Snapshot(StepEntry step) => step.Record with { Calls = [.. step.Calls.OrderBy(c => c.Ordinal)] };

    private static (int Index, ToolCallView Call) Call(StepEntry step, string callId)
    {
        var index = step.Calls.FindIndex(c => string.Equals(c.CallId, callId, StringComparison.Ordinal));
        return index >= 0 ? (index, step.Calls[index]) : throw new InvalidOperationException($"Step {step.Record.Index} has no call '{callId}'.");
    }

    private static void Runnable(ToolCallView call)
    {
        if (call.State is ToolCallState.Denied or ToolCallState.Rejected)
        {
            throw new InvalidOperationException($"The call '{call.CallId}' was {call.State.ToString().ToLowerInvariant()}; it does not run.");
        }

        if (call.State is ToolCallState.Completed or ToolCallState.Failed)
        {
            throw new InvalidOperationException($"The call '{call.CallId}' has a recorded result; it is not run again (STA-14).");
        }

        if (call.Verdict == ToolVerdict.Approval && call.Decision != ToolDecisionKind.Approved)
        {
            throw new InvalidOperationException($"The call '{call.CallId}' waits for a decision; it does not run before it is approved.");
        }
    }

    private RunEntry Run(TenantId tenant, RunId run) =>
        _state.Find(tenant)?.Runs.GetValueOrDefault(run) ?? throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");

    private StepEntry Find(TenantId tenant, RunId run, int stepIndex) =>
        Run(tenant, run).Steps.GetValueOrDefault(stepIndex)
        ?? throw new InvalidOperationException($"Step {stepIndex} of the run '{run}' has no recorded response (T1).");

    private StepEntry Open(TenantId tenant, RunId run, int stepIndex)
    {
        var step = Find(tenant, run, stepIndex);
        Writable(step);
        return step;
    }

    private static void Writable(StepEntry step)
    {
        if (step.Record.State == StepState.Committed)
        {
            throw new InvalidOperationException($"Step {step.Record.Index} of the run '{step.Record.Run}' is committed; it takes no further write.");
        }
    }
}
