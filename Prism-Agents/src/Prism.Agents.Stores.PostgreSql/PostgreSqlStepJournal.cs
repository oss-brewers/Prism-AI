using System.Text.Json;
using NpgsqlTypes;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The step journal on PostgreSQL (design 02, sections 4.5 and 6): each of the writes T1 to T5 is one function of the schema, so one round
/// trip and one transaction that locks the run's row; the step commit is conditional on the run's next step. The view of a step is one batch of
/// three statements.</summary>
internal sealed class PostgreSqlStepJournal(PostgreSqlDatabase db) : IStepJournal
{
    private static readonly string ResponseCall = Call("record_response", "text", "text", "integer", "text", "text", "bytea", "bytea", "text", "bigint",
        "bigint", "bigint", "bigint", "bigint", "numeric", "text", "text", "integer", "boolean", "jsonb", "timestamptz", "timestamptz", "text[]", "integer[]",
        "text[]", "text[]", "text[]", "bytea[]", "bytea[]", "text[]", "text[]", "text[]", "bytea[]");

    private static readonly string DecisionsCall = Call("record_decisions", "text", "text", "integer", "text[]", "text[]", "text[]", "bytea[]", "timestamptz[]");

    private static readonly string StartedCall = Call("mark_call_started", "text", "text", "integer", "text", "timestamptz");

    private static readonly string ResultCall = Call("record_result", "text", "text", "integer", "text", "boolean", "bytea", "bytea", "text", "boolean", "text",
        "timestamptz", "text", "timestamptz", "bigint", "text", "text", "text", "text", "text", "text", "text", "text", "text");

    // T5 with the version of the agent that holds the conversation (V0009; STA-16).
    private static readonly string CommitCall = Call("commit_step", ["text", "text", "integer", "text", "timestamptz", "bytea", "text", "text", "bigint", "bigint", "bigint",
        "numeric", "text", "bigint", "text", "text", "bytea", "bytea", "jsonb", .. MessageTypes]);

    // The terms of the approvals a response's calls wait for (WP-4.6), written in the transaction of T1. A response recorded first by another
    // segment wrote its own: terms are written only where none are.
    private const string ApprovalTerms = """
        UPDATE prism_agents.run_tool_calls c SET approval_terms = p.terms::jsonb
        FROM unnest($4::text[], $5::text[]) AS p (call_id, terms)
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = p.call_id AND c.approval_terms IS NULL
        """;

    // The comment of a decision (WP-4.11), written in the transaction of T2 beside the decision it belongs to: a call that kept an earlier
    // decision keeps its comment.
    private const string DecisionReasons = """
        UPDATE prism_agents.run_tool_calls c SET decision_reason = p.reason
        FROM unnest($4::text[], $5::text[], $6::text[], $7::timestamptz[]) AS p (call_id, reason, decided_by, decided_at)
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = p.call_id AND c.decision_reason IS NULL
            AND c.decided_by IS NOT DISTINCT FROM p.decided_by AND c.decided_at = p.decided_at
        """;

    // An approval that carried an approver's edit (V0011; design 08, section 4.2), marked in the transaction of T2 beside the decision it belongs
    // to: a call that kept an earlier decision keeps that decision's mark.
    private const string ApproverEdits = """
        UPDATE prism_agents.run_tool_calls c SET arguments_edited_by_approver = true
        FROM unnest($4::text[], $5::text[], $6::timestamptz[]) AS p (call_id, decided_by, decided_at)
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = p.call_id AND c.decision = 'approved'
            AND c.decided_by IS NOT DISTINCT FROM p.decided_by AND c.decided_at = p.decided_at
        """;

    // The arguments an approver proposes for a call that waits (WP-4.7): kept only while the call has no decision.
    private const string ProposedArguments = """
        UPDATE prism_agents.run_tool_calls c SET proposed_arguments = $5, proposed_arguments_sha256 = $6
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = $4 AND c.verdict = 'approval' AND c.decision IS NULL
            AND c.state = 'proposed'
        """;

    // A proposal served its decision, written in the transaction of T2: the edit that runs is then the effective arguments.
    private const string ClearProposals = """
        UPDATE prism_agents.run_tool_calls c SET proposed_arguments = NULL, proposed_arguments_sha256 = NULL
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = ANY($4::text[]) AND c.decision IS NOT NULL
            AND c.proposed_arguments IS NOT NULL
        """;

    private const string PendingResponse =
        "UPDATE prism_agents.run_steps SET response_redacted = $4 WHERE tenant_id = $1 AND run_id = $2 AND step_index = $3 AND state = 'responded' AND response = $5";

    private const string PendingArguments = """
        UPDATE prism_agents.run_tool_calls c SET arguments_redacted = p.redacted, effective_arguments_redacted = p.effective_redacted
        FROM unnest($4::text[], $5::bytea[], $6::bytea[], $7::bytea[]) AS p (call_id, exact, redacted, effective_redacted)
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = p.call_id AND c.arguments = p.exact
        """;

    private const string PendingEdits = """
        UPDATE prism_agents.run_tool_calls c SET effective_arguments_redacted = p.redacted
        FROM unnest($4::text[], $5::bytea[], $6::bytea[]) AS p (call_id, exact, redacted)
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND c.call_id = p.call_id AND c.effective_arguments = p.exact
        """;

    private const string SwapResponse = """
        UPDATE prism_agents.run_steps SET response = response_redacted, response_redacted = NULL
        WHERE tenant_id = $1 AND run_id = $2 AND step_index = $3 AND state = 'committed' AND response_redacted IS NOT NULL
        """;

    private const string SwapArguments = """
        UPDATE prism_agents.run_tool_calls c SET arguments = coalesce(c.arguments_redacted, c.arguments),
            effective_arguments = coalesce(c.effective_arguments_redacted, c.effective_arguments), arguments_redacted = NULL, effective_arguments_redacted = NULL
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND c.step_index = $3 AND (c.arguments_redacted IS NOT NULL OR c.effective_arguments_redacted IS NOT NULL)
            AND EXISTS (SELECT 1 FROM prism_agents.run_steps s WHERE s.tenant_id = $1 AND s.run_id = $2 AND s.step_index = $3 AND s.state = 'committed')
        """;

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct)
    {
        var t = Wire.Tenant(tenant);
        return await db.RunAsync(tenant, "journal.read", async session =>
        {
            await using var batch = session.Batch(
                ($"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", [t, run.Value]),
                ($"SELECT {StepColumns} FROM prism_agents.run_steps WHERE tenant_id = $1 AND run_id = $2 AND step_index = $3", [t, run.Value, stepIndex]),
                ($"SELECT {CallColumns} FROM prism_agents.run_tool_calls WHERE tenant_id = $1 AND run_id = $2 AND step_index = $3 ORDER BY ordinal, call_id", [t, run.Value, stepIndex]));
            await using var reader = await session.ReadAsync(batch, ct);
            var record = await reader.ReadAsync(ct) ? await RunAsync(reader, db.Content, ct) : null;
            await reader.NextResultAsync(ct);
            var step = await reader.ReadAsync(ct) ? await StepAsync(reader, [], db.Content, ct) : null;
            await reader.NextResultAsync(ct);
            var calls = new List<ToolCallView>();
            while (await reader.ReadAsync(ct))
            {
                calls.Add(await CallAsync(reader, db.Content, ct));
            }

            return new StepJournalView(record, step is null ? null : step with { Calls = calls });
        }, ct);
    }

    public async ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(calls);
        // What a resumed step needs exactly, the response and the calls' arguments, is kept exact (and encrypted) until the step's commit
        // replaces it with its redacted form, written beside it now; with the lossy resume it is redacted at once (design 02, section 9; ADR-017).
        var t = Wire.Tenant(tenant);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var (body, sha, pendingBody) = Resume(tenant, key, Bind.Response(tenant, run.Value, stepIndex), response.Response);
        var arguments = calls.Select(c => Resume(tenant, key, Bind.Arguments(tenant, run.Value, stepIndex, c.CallId), c.Arguments)).ToArray();
        var effective = calls.Select(c => c.EffectiveArguments is { } e ? Resume(tenant, key, Bind.Effective(tenant, run.Value, stepIndex, c.CallId), e) : default).ToArray();
        var usage = response.Usage;
        await db.RunAsync(tenant, "journal.record_response", async session =>
        {
            var statements = new List<(string, object?[])>
            {
                (ResponseCall, [t, run.Value, stepIndex, response.AgentName, response.Model, body, sha, response.FinishReason,
                usage.InputTokens, usage.OutputTokens, usage.CachedTokens, usage.CacheWriteTokens, usage.ReasoningTokens, usage.Cost, usage.Currency, usage.PriceVersion,
                response.Attempts, response.FailedOver, response.RequestManifest?.GetRawText(), Wire.Utc(response.StartedAt), Wire.Utc(response.RespondedAt),
                Array(NpgsqlDbType.Text, calls.Select(c => c.CallId).ToArray()),
                Array(NpgsqlDbType.Integer, calls.Select(c => c.Ordinal).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => c.Tool).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => Wire.Name(c.Risk)).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => Wire.Name(c.Origin)).ToArray()),
                Array(NpgsqlDbType.Bytea, arguments.Select(a => a.Envelope).ToArray()),
                Array(NpgsqlDbType.Bytea, arguments.Select(a => a.Sha256).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => Wire.Name(c.Verdict)).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => c.VerdictReason).ToArray()),
                Array(NpgsqlDbType.Text, calls.Select(c => c.ApprovalRef).ToArray()),
                Array(NpgsqlDbType.Bytea, effective.Select(e => e.Envelope).ToArray())]),
            };

            var waiting = calls.Where(c => c.Approval is not null).ToList();
            if (waiting.Count > 0)
            {
                statements.Add((ApprovalTerms, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, waiting.Select(c => c.CallId).ToArray()),
                    Array(NpgsqlDbType.Text, waiting.Select(c => StoreJson.Write(c.Approval)).ToArray())]));
            }

            // The redacted forms are written only where this write's exact value is the one kept, so that a response recorded first by another
            // segment never takes them (each envelope is unique, by its nonce or its content).
            if (pendingBody is not null)
            {
                statements.Add((PendingResponse, [t, run.Value, stepIndex, pendingBody, body]));
            }

            var pending = calls.Select((c, i) => (c.CallId, Exact: arguments[i].Envelope, Redacted: arguments[i].Pending, Effective: effective[i].Envelope, EffectiveRedacted: effective[i].Pending))
                .Where(p => p.Redacted is not null || p.EffectiveRedacted is not null).ToList();
            if (pending.Count > 0)
            {
                statements.Add((PendingArguments, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, pending.Select(p => p.CallId).ToArray()),
                    Array(NpgsqlDbType.Bytea, pending.Select(p => p.Exact).ToArray()), Array(NpgsqlDbType.Bytea, pending.Select(p => p.Redacted).ToArray()),
                    Array(NpgsqlDbType.Bytea, pending.Select(p => p.EffectiveRedacted).ToArray())]));
            }

            await using var batch = session.Batch([.. statements]);
            return await session.ExecuteAsync(batch, ct);
        }, ct);
    }

    public async ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        var t = Wire.Tenant(tenant);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var edits = decisions.Select(d => d.EffectiveArguments is { } e ? Resume(tenant, key, Bind.Effective(tenant, run.Value, stepIndex, d.CallId), e) : default).ToArray();
        await db.RunAsync(tenant, "journal.record_decisions", async session =>
        {
            var statements = new List<(string, object?[])>
            {
                (DecisionsCall, [t, run.Value, stepIndex,
                    Array(NpgsqlDbType.Text, decisions.Select(d => d.CallId).ToArray()),
                    Array(NpgsqlDbType.Text, decisions.Select(d => Wire.Name(d.Decision)).ToArray()),
                    Array(NpgsqlDbType.Text, decisions.Select(d => d.DecidedBy).ToArray()),
                    Array(NpgsqlDbType.Bytea, edits.Select(e => e.Envelope).ToArray()),
                    Array(NpgsqlDbType.TimestampTz, decisions.Select(d => Wire.Utc(d.At)).ToArray())]),
            };

            statements.Add((ClearProposals, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, decisions.Select(d => d.CallId).ToArray())]));
            var approverEdits = decisions.Where(d => d.Decision == ToolDecisionKind.Approved && d.EffectiveArguments is not null).ToList();
            if (approverEdits.Count > 0)
            {
                statements.Add((ApproverEdits, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, approverEdits.Select(d => d.CallId).ToArray()),
                    Array(NpgsqlDbType.Text, approverEdits.Select(d => d.DecidedBy).ToArray()), Array(NpgsqlDbType.TimestampTz, approverEdits.Select(d => Wire.Utc(d.At)).ToArray())]));
            }

            var commented = decisions.Where(d => d.Reason is not null).ToList();
            if (commented.Count > 0)
            {
                statements.Add((DecisionReasons, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, commented.Select(d => d.CallId).ToArray()),
                    Array(NpgsqlDbType.Text, commented.Select(d => d.Reason).ToArray()), Array(NpgsqlDbType.Text, commented.Select(d => d.DecidedBy).ToArray()),
                    Array(NpgsqlDbType.TimestampTz, commented.Select(d => Wire.Utc(d.At)).ToArray())]));
            }

            // An approver's edit replaces screening's arguments, and its redacted form (or none) replaces screening's pending one, where the edit is
            // the one kept.
            if (db.Content.Redacts && !db.Content.AllowLossyResume && edits.Any(e => e.Envelope is not null))
            {
                var edited = decisions.Select((d, i) => (d.CallId, edits[i])).Where(p => p.Item2.Envelope is not null).ToList();
                statements.Add((PendingEdits, [t, run.Value, stepIndex, Array(NpgsqlDbType.Text, edited.Select(p => p.CallId).ToArray()),
                    Array(NpgsqlDbType.Bytea, edited.Select(p => p.Item2.Envelope).ToArray()), Array(NpgsqlDbType.Bytea, edited.Select(p => p.Item2.Pending).ToArray())]));
            }

            await using var batch = session.Batch([.. statements]);
            return await session.ExecuteAsync(batch, ct);
        }, ct);
    }

    public async ValueTask<bool> RecordProposedArgumentsAsync(TenantId tenant, RunId run, int stepIndex, string callId, JsonElement arguments, string sha256, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);

        // Sealed as the call's arguments are; a lossy resume redacts it at once, as it does them (design 02, section 9).
        var binding = Bind.Proposed(tenant, run.Value, stepIndex, callId);
        var stored = ContentProtector.Seal(key, binding, db.Content.RedactsResumeContentAtOnce ? db.Content.Redact(tenant, arguments) : arguments);
        return await db.RunAsync(tenant, "journal.record_proposal", async session =>
        {
            await using var command = session.Command(ProposedArguments, Wire.Tenant(tenant), run.Value, stepIndex, callId, stored, Convert.FromHexString(sha256));
            return await session.ExecuteAsync(command, ct) > 0;
        }, ct);
    }

    public async ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callId);
        return await db.RunAsync(tenant, "journal.mark_call_started", async session =>
        {
            await using var batch = session.Command(StartedCall, Wire.Tenant(tenant), run.Value, stepIndex, callId, Wire.Utc(startedAt));
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return reader.GetInt32(0);
        }, ct);
    }

    public async ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callId);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(audit);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var (body, sha) = result.Result is { } value
            ? Sealed.Of(key, Bind.Result(tenant, run.Value, stepIndex, callId), value, db.Content.Redact(tenant, value))
            : default;
        var a = PostgreSqlAuditStore.Draft(audit);
        await db.RunAsync(tenant, "journal.record_result", async session =>
        {
            await using var batch = session.Command(ResultCall, Wire.Tenant(tenant), run.Value, stepIndex, callId, result.Succeeded, Typed(NpgsqlDbType.Bytea, body),
                Typed(NpgsqlDbType.Bytea, sha), result.ResultFile?.Value, result.Truncated, result.ErrorCode, Wire.Utc(result.CompletedAt),
                a.Id, Wire.Utc(a.At), a.At.UtcTicks, a.ActorKind, a.ActorId, a.Action, a.TargetKind, a.TargetId, a.Outcome, a.Run, a.TraceId, a.Details);
            return await session.ExecuteAsync(batch, ct);
        }, ct);
    }

    public async ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var usage = commit.Usage;
        var end = commit.End;
        var t = Wire.Tenant(tenant);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var (output, outputSha) = Output(db.Content, key, tenant, run.Value, end);
        var messages = Messages(commit.Messages, db.Content, key, tenant, session: string.Empty, firstSeq: null);
        return await db.RunAsync(tenant, "journal.commit_step", async session =>
        {
            // The session's state is bound to its session's row, which the commit does not name: it costs a read, only when the state changes.
            byte[]? state = null;
            if (commit.SessionState is { } s)
            {
                await using var lookup = session.Command("SELECT session_id FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", t, run.Value);
                await using var found = await session.ReadAsync(lookup, ct);
                var owner = await found.ReadAsync(ct) ? found.GetString(0) : throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");
                state = ContentProtector.Seal(key, Bind.State(tenant, owner), db.Content.Redact(tenant, s));
            }

            object?[] parameters =
            [
                Wire.Tenant(tenant), run.Value, stepIndex, commit.Writer, Wire.Utc(commit.CommittedAt), Typed(NpgsqlDbType.Bytea, state), commit.ActiveAgent,
                commit.ActiveAgent is null ? null : commit.ActiveAgentVersion,
                usage.InputTokens, usage.OutputTokens, usage.CachedTokens, usage.Cost, usage.Currency, (long)commit.ActiveTime.TotalMilliseconds,
                Wire.Name(end?.Status), Wire.Name(end?.Reason), Typed(NpgsqlDbType.Bytea, output), Typed(NpgsqlDbType.Bytea, outputSha),
                StoreJson.WriteError(end?.Error), .. messages,
            ];

            // With a redactor, the step's commit replaces what a resumed step needed exactly with its redacted form, in the same transaction, once
            // the step is committed by whichever segment (design 02, section 9).
            var swap = db.Content.Redacts && !db.Content.AllowLossyResume;
            await using var batch = swap
                ? session.Batch((CommitCall, parameters), (SwapResponse, [t, run.Value, stepIndex]), (SwapArguments, [t, run.Value, stepIndex]))
                : session.Command(CommitCall, parameters);
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            var outcome = reader.GetString(0) switch
            {
                "committed" => StepCommitResult.Committed,
                "already_committed" => StepCommitResult.AlreadyCommitted,
                _ => StepCommitResult.Superseded,
            };
            while (await reader.NextResultAsync(ct))
            {
            }

            return outcome;
        }, ct);
    }

    // Content a resumed step needs exactly (design 02, section 9): the value to write, sealed exact unless the lossy resume redacts it at once;
    // its SHA-256 over the exact value; and, when the redactor changes it and the resume is exact, its redacted form, sealed for the same column,
    // which the step's commit puts in its place.
    private (byte[]? Envelope, byte[]? Sha256, byte[]? Pending) Resume(TenantId tenant, DataKey? key, ContentBinding binding, JsonElement exact)
    {
        var changed = db.Content.TryRedact(tenant, exact, out var redacted);
        var stored = Sealed.Of(key, binding, exact, changed && db.Content.AllowLossyResume ? redacted : exact);
        return (stored.Envelope, stored.Sha256, changed && !db.Content.AllowLossyResume ? ContentProtector.Seal(key, binding, redacted) : null);
    }
}
