using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>The step journal (design 02, section 6): the writes T1 to T5 of a step, each one transaction, each keyed so that writing it again
/// changes nothing. A write out of sequence is refused with an <see cref="InvalidOperationException"/>.</summary>
public interface IStepJournal
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Reads what the journal holds for a step, with the run's counters.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The view; empty when the tenant has no such run.</returns>
    ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct);

    /// <summary>T1: records the model's response and its calls with their verdicts. A step that has a response keeps the first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step: the run's next step.</param>
    /// <param name="response">The response.</param>
    /// <param name="calls">The calls it requested, in order.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the response is durable.</returns>
    ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct);

    /// <summary>T2: records the decisions on calls that waited. A call that has a decision keeps the first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="decisions">The decisions.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the decisions are durable.</returns>
    ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct);

    /// <summary>Keeps the arguments an approver proposes for a call that waits for a decision, with their SHA-256 (design 08, section 4.2;
    /// WP-4.7): a decision that approves with an edit names them by the hash, so that the edit itself never leaves the journal. A later proposal
    /// replaces an earlier one; a call that is decided, or does not wait, keeps none. Content: protected as the call's arguments are.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="callId">The call.</param>
    /// <param name="arguments">The proposed arguments.</param>
    /// <param name="sha256">Their SHA-256 in canonical form, in lower-case hexadecimal.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>Whether the proposal was kept: false for a call that is decided, does not wait, or does not exist.</returns>
    /// <remarks>A default member for a journal written before WP-4.7: it keeps nothing, so that an edit by hash is taken as a rejection.</remarks>
    ValueTask<bool> RecordProposedArgumentsAsync(TenantId tenant, RunId run, int stepIndex, string callId, System.Text.Json.JsonElement arguments, string sha256,
        CancellationToken ct) => ValueTask.FromResult(false);

    /// <summary>T3: marks a call started, before a tool that can change state executes (STA-4).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="callId">The call.</param>
    /// <param name="startedAt">When the attempt starts.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The attempt's number: 1, or higher after a restart.</returns>
    ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct);

    /// <summary>T4: records a call's result and its audit record, in one transaction (STA-14, SEC-7). A call that has a result keeps the first,
    /// and no second audit record is written.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="callId">The call.</param>
    /// <param name="result">The result.</param>
    /// <param name="audit">The audit record of the call.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the result is durable.</returns>
    ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct);

    /// <summary>T5: commits the step, conditionally on the run's next step being this one (STO-5): the step, its messages, the session's state,
    /// the run's counters and its end.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="commit">What the step writes.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>Whether the commit was applied, had been, or was superseded.</returns>
    ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct);
}
