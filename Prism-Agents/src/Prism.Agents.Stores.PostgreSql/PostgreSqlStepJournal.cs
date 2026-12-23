using NpgsqlTypes;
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
        "text[]", "text[]", "text[]", "bytea[]", "bytea[]", "text[]", "text[]", "text[]");

    private static readonly string DecisionsCall = Call("record_decisions", "text", "text", "integer", "text[]", "text[]", "text[]", "bytea[]", "timestamptz[]");

    private static readonly string StartedCall = Call("mark_call_started", "text", "text", "integer", "text", "timestamptz");

    private static readonly string ResultCall = Call("record_result", "text", "text", "integer", "text", "boolean", "bytea", "bytea", "text", "boolean", "text",
        "timestamptz", "text", "timestamptz", "bigint", "text", "text", "text", "text", "text", "text", "text", "text", "text");

    private static readonly string CommitCall = Call("commit_step", ["text", "text", "integer", "text", "timestamptz", "bytea", "text", "bigint", "bigint", "bigint",
        "numeric", "text", "bigint", "text", "text", "bytea", "bytea", "jsonb", .. MessageTypes]);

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
            var record = await reader.ReadAsync(ct) ? Run(reader) : null;
            await reader.NextResultAsync(ct);
            var step = await reader.ReadAsync(ct) ? Step(reader, []) : null;
            await reader.NextResultAsync(ct);
            var calls = new List<ToolCallView>();
            while (await reader.ReadAsync(ct))
            {
                calls.Add(Call(reader));
            }

            return new StepJournalView(record, step is null ? null : step with { Calls = calls });
        }, ct);
    }

    public async ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(calls);
        var (body, sha) = Envelope.Json(response.Response);
        var arguments = calls.Select(c => Envelope.Json(c.Arguments)).ToArray();
        var usage = response.Usage;
        await db.RunAsync(tenant, "journal.record_response", async session =>
        {
            await using var batch = session.Command(ResponseCall, Wire.Tenant(tenant), run.Value, stepIndex, response.AgentName, response.Model, body, sha, response.FinishReason,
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
                Array(NpgsqlDbType.Text, calls.Select(c => c.ApprovalRef).ToArray()));
            return await session.ExecuteAsync(batch, ct);
        }, ct);
    }

    public async ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        await db.RunAsync(tenant, "journal.record_decisions", async session =>
        {
            await using var batch = session.Command(DecisionsCall, Wire.Tenant(tenant), run.Value, stepIndex,
                Array(NpgsqlDbType.Text, decisions.Select(d => d.CallId).ToArray()),
                Array(NpgsqlDbType.Text, decisions.Select(d => Wire.Name(d.Decision)).ToArray()),
                Array(NpgsqlDbType.Text, decisions.Select(d => d.DecidedBy).ToArray()),
                Array(NpgsqlDbType.Bytea, decisions.Select(d => d.EffectiveArguments is { } e ? Envelope.Json(e).Envelope : null).ToArray()),
                Array(NpgsqlDbType.TimestampTz, decisions.Select(d => Wire.Utc(d.At)).ToArray()));
            return await session.ExecuteAsync(batch, ct);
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
        var (body, sha) = result.Result is { } value ? Envelope.Json(value) : (null, null);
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
        var (output, outputSha) = Output(end);
        var state = commit.SessionState is { } s ? Envelope.Json(s).Envelope : null;
        return await db.RunAsync(tenant, "journal.commit_step", async session =>
        {
            object?[] parameters =
            [
                Wire.Tenant(tenant), run.Value, stepIndex, commit.Writer, Wire.Utc(commit.CommittedAt), Typed(NpgsqlDbType.Bytea, state), commit.ActiveAgent,
                usage.InputTokens, usage.OutputTokens, usage.CachedTokens, usage.Cost, usage.Currency, (long)commit.ActiveTime.TotalMilliseconds,
                Wire.Name(end?.Status), Wire.Name(end?.Reason), Typed(NpgsqlDbType.Bytea, output), Typed(NpgsqlDbType.Bytea, outputSha),
                StoreJson.WriteError(end?.Error), .. Messages(commit.Messages),
            ];
            await using var batch = session.Command(CommitCall, parameters);
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return reader.GetString(0) switch
            {
                "committed" => StepCommitResult.Committed,
                "already_committed" => StepCommitResult.AlreadyCommitted,
                _ => StepCommitResult.Superseded,
            };
        }, ct);
    }
}
