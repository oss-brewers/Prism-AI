using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Stores.PostgreSql.Internal;

/// <summary>The column lists the stores select, and the readers that turn a row into a record of the contract. A column list and its reader are
/// side by side, so that an ordinal cannot drift from its column.</summary>
internal static class Rows
{
    public const string RunColumns = "tenant_id, id, root_run_id, parent_run_id, parent_call_id, depth, session_id, user_id, agent_name, agent_version, " +
        "config_hash, active_agent, idempotency_key, request_hash, settings_version, limits::text, dry_run, trace_parent, mode, status, status_at, " +
        "projected_sequence, host_ref, next_step, step_count, input_tokens, output_tokens, cached_tokens, cost, currency, active_ms, output, end_reason, " +
        "error::text, created_at, started_at, finished_at, tree_version, active_agent_version";

    public static async ValueTask<RunRecord> RunAsync(NpgsqlDataReader r, ContentProtector content, CancellationToken ct)
    {
        var tenant = new TenantId(r.GetString(0));
        var (output, structured) = r.IsDBNull(31) ? (null, null)
            : Output(await content.OpenJsonAsync(Bind.Output(tenant, r.GetString(1)), r.GetFieldValue<byte[]>(31), ct));
        return new RunRecord
        {
            Tenant = tenant,
            Id = new RunId(r.GetString(1)),
            RootRun = new RunId(r.GetString(2)),
            ParentRun = r.IsDBNull(3) ? null : new RunId(r.GetString(3)),
            ParentCallId = Text(r, 4),
            Depth = r.GetInt32(5),
            Session = new SessionId(r.GetString(6)),
            User = r.IsDBNull(7) ? null : new UserId(r.GetString(7)),
            AgentName = r.GetString(8),
            AgentVersion = r.GetString(9),
            ConfigHash = r.GetString(10),
            ActiveAgent = Text(r, 11),
            IdempotencyKey = Text(r, 12),
            RequestHash = Text(r, 13),
            SettingsVersion = r.IsDBNull(14) ? null : r.GetInt32(14),
            Limits = StoreJson.Read<RunLimits>(r.GetString(15)),
            DryRun = r.GetBoolean(16),
            TraceParent = Text(r, 17),
            Mode = Wire.Parse<RunStartMode>(r.GetString(18)),
            Status = Wire.Parse<RunStatus>(r.GetString(19)),
            StatusAt = Wire.At(r.GetDateTime(20)),
            ProjectedSequence = r.GetInt64(21),
            HostReference = Text(r, 22),
            NextStep = r.GetInt32(23),
            StepCount = r.GetInt32(24),
            InputTokens = r.GetInt64(25),
            OutputTokens = r.GetInt64(26),
            CachedTokens = r.GetInt64(27),
            Cost = r.IsDBNull(28) ? null : r.GetDecimal(28),
            Currency = Text(r, 29),
            ActiveTime = TimeSpan.FromMilliseconds(r.GetInt64(30)),
            Output = output,
            StructuredOutput = structured,
            EndReason = r.IsDBNull(32) ? null : Wire.Parse<RunEndReason>(r.GetString(32)),
            Error = StoreJson.ReadError(Text(r, 33)),
            CreatedAt = Wire.At(r.GetDateTime(34)),
            StartedAt = Time(r, 35),
            FinishedAt = Time(r, 36),
            TreeVersion = r.GetInt64(37),
            ActiveAgentVersion = Text(r, 38),
        };
    }

    public const string SessionColumns = "tenant_id, id, user_id, entry_agent, active_agent, state, next_seq, created_at, updated_at, expires_at";

    public static async ValueTask<SessionRecord> SessionAsync(NpgsqlDataReader r, ContentProtector content, CancellationToken ct) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Id = new SessionId(r.GetString(1)),
        User = r.IsDBNull(2) ? null : new UserId(r.GetString(2)),
        EntryAgent = r.GetString(3),
        ActiveAgent = r.GetString(4),
        State = r.IsDBNull(5) ? null : await content.OpenJsonAsync(Bind.State(new TenantId(r.GetString(0)), r.GetString(1)), r.GetFieldValue<byte[]>(5), ct),
        NextSeq = r.GetInt64(6),
        CreatedAt = Wire.At(r.GetDateTime(7)),
        UpdatedAt = Wire.At(r.GetDateTime(8)),
        ExpiresAt = Time(r, 9),
    };

    public const string MessageColumns = "tenant_id, session_id, seq, run_id, step_index, ordinal, role, author_agent, content, content_sha256, tokens, created_at";

    public static async ValueTask<StoredMessage> MessageAsync(NpgsqlDataReader r, ContentProtector content, CancellationToken ct) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Session = new SessionId(r.GetString(1)),
        Seq = r.GetInt64(2),
        Run = r.IsDBNull(3) ? null : new RunId(r.GetString(3)),
        Step = r.IsDBNull(4) ? null : r.GetInt32(4),
        Ordinal = r.GetInt32(5),
        Role = r.GetString(6),
        AuthorAgent = Text(r, 7),
        Content = await content.OpenJsonAsync(Bind.Message(new TenantId(r.GetString(0)), r.GetString(1), r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetInt32(4), r.GetInt32(5), r.GetInt64(2)), r.GetFieldValue<byte[]>(8), ct),
        ContentSha256 = Wire.Hex(r.GetFieldValue<byte[]>(9)),
        Tokens = r.IsDBNull(10) ? null : r.GetInt32(10),
        CreatedAt = Wire.At(r.GetDateTime(11)),
    };

    public const string StepColumns = "tenant_id, run_id, step_index, agent_name, state, model, request_manifest::text, response, response_sha256, finish_reason, " +
        "input_tokens, output_tokens, cached_tokens, cache_write_tokens, reasoning_tokens, cost, currency, price_version, model_attempts, failed_over, " +
        "started_at, responded_at, committed_at, committed_by";

    public static async ValueTask<StepRecord> StepAsync(NpgsqlDataReader r, IReadOnlyList<ToolCallView> calls, ContentProtector content, CancellationToken ct) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Run = new RunId(r.GetString(1)),
        Index = r.GetInt32(2),
        State = Wire.Parse<StepState>(r.GetString(4)),
        Response = new ModelResponseRecord
        {
            AgentName = r.GetString(3),
            Model = Text(r, 5),
            RequestManifest = r.IsDBNull(6) ? null : Parse(r.GetString(6)),
            Response = await content.OpenJsonAsync(Bind.Response(new TenantId(r.GetString(0)), r.GetString(1), r.GetInt32(2)), r.GetFieldValue<byte[]>(7), ct),
            FinishReason = Text(r, 9),
            Usage = new StepUsage
            {
                InputTokens = Long(r, 10),
                OutputTokens = Long(r, 11),
                CachedTokens = Long(r, 12),
                CacheWriteTokens = Long(r, 13),
                ReasoningTokens = Long(r, 14),
                Cost = r.IsDBNull(15) ? null : r.GetDecimal(15),
                Currency = Text(r, 16),
                PriceVersion = Text(r, 17),
            },
            Attempts = r.GetInt32(18),
            FailedOver = r.GetBoolean(19),
            StartedAt = Wire.At(r.GetDateTime(20)),
            RespondedAt = Wire.At(r.GetDateTime(21)),
        },
        ResponseSha256 = Wire.Hex(r.GetFieldValue<byte[]>(8)),
        Calls = calls,
        CommittedAt = Time(r, 22),
        CommittedBy = Text(r, 23),
    };

    public const string CallColumns = "tenant_id, run_id, step_index, call_id, ordinal, tool, risk, origin, arguments, arguments_sha256, effective_arguments, " +
        "verdict, verdict_reason, approval_ref, decision, decided_by, state, attempts, result, result_sha256, result_file_id, truncated, error_code, " +
        "started_at, completed_at, approval_terms, decision_reason, proposed_arguments, proposed_arguments_sha256, arguments_edited_by_approver";

    public static async ValueTask<ToolCallView> CallAsync(NpgsqlDataReader r, ContentProtector content, CancellationToken ct) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Run = new RunId(r.GetString(1)),
        Step = r.GetInt32(2),
        CallId = r.GetString(3),
        Ordinal = r.GetInt32(4),
        Tool = r.GetString(5),
        Risk = Wire.Parse<ToolRisk>(r.GetString(6)),
        Origin = Wire.Parse<ToolCallOrigin>(r.GetString(7)),
        Arguments = await content.OpenJsonAsync(Bind.Arguments(new TenantId(r.GetString(0)), r.GetString(1), r.GetInt32(2), r.GetString(3)), r.GetFieldValue<byte[]>(8), ct),
        ArgumentsSha256 = Wire.Hex(r.GetFieldValue<byte[]>(9)),
        EffectiveArguments = r.IsDBNull(10) ? null
            : await content.OpenJsonAsync(Bind.Effective(new TenantId(r.GetString(0)), r.GetString(1), r.GetInt32(2), r.GetString(3)), r.GetFieldValue<byte[]>(10), ct),
        Verdict = Wire.Parse<ToolVerdict>(r.GetString(11)),
        VerdictReason = Text(r, 12),
        ApprovalRef = Text(r, 13),
        Decision = r.IsDBNull(14) ? null : Wire.Parse<ToolDecisionKind>(r.GetString(14)),
        DecidedBy = Text(r, 15),
        State = Wire.Parse<ToolCallState>(r.GetString(16)),
        Attempts = r.GetInt32(17),
        Result = r.IsDBNull(18) ? null
            : await content.OpenJsonAsync(Bind.Result(new TenantId(r.GetString(0)), r.GetString(1), r.GetInt32(2), r.GetString(3)), r.GetFieldValue<byte[]>(18), ct),
        ResultSha256 = r.IsDBNull(19) ? null : Wire.Hex(r.GetFieldValue<byte[]>(19)),
        ResultFile = r.IsDBNull(20) ? null : new FileId(r.GetString(20)),
        Truncated = r.GetBoolean(21),
        ErrorCode = Text(r, 22),
        StartedAt = Time(r, 23),
        CompletedAt = Time(r, 24),
        Approval = r.IsDBNull(25) ? null : StoreJson.Read<Approvals.ApprovalTerms>(r.GetString(25)),
        DecisionReason = Text(r, 26),
        ProposedArguments = r.IsDBNull(27) ? null
            : await content.OpenJsonAsync(Bind.Proposed(new TenantId(r.GetString(0)), r.GetString(1), r.GetInt32(2), r.GetString(3)), r.GetFieldValue<byte[]>(27), ct),
        ProposedArgumentsSha256 = r.IsDBNull(28) ? null : Wire.Hex(r.GetFieldValue<byte[]>(28)),
        ArgumentsEditedByApprover = r.GetBoolean(29),
    };

    public const string TenantColumns = "tenant_id, status, display_name, settings_version, created_at, suspended_at";

    public static TenantRecord Tenant(NpgsqlDataReader r) => new()
    {
        Id = new TenantId(r.GetString(0)),
        Status = Wire.Parse<TenantStatus>(r.GetString(1)),
        DisplayName = Text(r, 2),
        SettingsVersion = r.GetInt32(3),
        CreatedAt = Wire.At(r.GetDateTime(4)),
        SuspendedAt = Time(r, 5),
    };

    public const string FileColumns = "tenant_id, id, name, media_type, run_id, session_id, origin, size_bytes, sha256, created_at, expires_at";

    public static FileRecord File(NpgsqlDataReader r) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Id = new FileId(r.GetString(1)),
        Name = r.GetString(2),
        MediaType = r.GetString(3),
        Run = r.IsDBNull(4) ? null : new RunId(r.GetString(4)),
        Session = r.IsDBNull(5) ? null : new SessionId(r.GetString(5)),
        Origin = Wire.Parse<FileOrigin>(r.GetString(6)),
        SizeBytes = r.GetInt64(7),
        Sha256 = Wire.Hex(r.GetFieldValue<byte[]>(8)),
        CreatedAt = Wire.At(r.GetDateTime(9)),
        ExpiresAt = Time(r, 10),
    };

    public const string AuditColumns = "tenant_id, sequence, id, actor_kind, actor_id, action, target_kind, target_id, outcome, run_id, trace_id, details::text, " +
        "at, prev_hash, hash";

    public static AuditRecord Audit(NpgsqlDataReader r) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Sequence = r.GetInt64(1),
        Id = r.GetString(2),
        ActorKind = r.GetString(3),
        ActorId = r.GetString(4),
        Action = r.GetString(5),
        TargetKind = r.GetString(6),
        TargetId = r.GetString(7),
        Outcome = r.GetString(8),
        Run = r.IsDBNull(9) ? null : new RunId(r.GetString(9)),
        TraceId = Text(r, 10),
        Details = StoreJson.ReadDetails(r.GetString(11)),
        At = Wire.At(r.GetDateTime(12)),
        PrevHash = Wire.Hex(r.GetFieldValue<byte[]>(13)),
        Hash = Wire.Hex(r.GetFieldValue<byte[]>(14)),
    };

    /// <summary>The run's output as one value: its text and its structured value; null when it has neither.</summary>
    public static JsonElement? OutputValue(RunEnd? end) => end is null || (end.Output is null && end.StructuredOutput is null)
        ? null
        : JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement?>
        {
            ["text"] = end.Output is null ? null : JsonSerializer.SerializeToElement(end.Output),
            ["structured"] = end.StructuredOutput,
        });

    /// <summary>The run's output as it is stored: redacted, then sealed for the run's row; its SHA-256 over the exact output.</summary>
    public static (byte[]? Envelope, byte[]? Sha256) Output(ContentProtector content, DataKey? key, TenantId tenant, string run, RunEnd? end)
    {
        if (OutputValue(end) is not { } value)
        {
            return (null, null);
        }

        var sealedOutput = Sealed.Of(key, Bind.Output(tenant, run), value, content.Redact(tenant, value));
        return (sealedOutput.Envelope, sealedOutput.Sha256);
    }

    /// <summary>Messages as the parameters of the functions that append them: one array per column, each content redacted and sealed for its
    /// place (<see cref="Bind.Message"/>). <paramref name="firstSeq"/> is the sequence of the first message where the append names it.</summary>
    public static object[] Messages(IReadOnlyList<NewMessage> messages, ContentProtector protector, DataKey? key, TenantId tenant, string session, long? firstSeq)
    {
        var content = messages.Select((m, i) => Sealed.Of(key, Bind.Message(tenant, session, m.Run?.Value, m.Step, m.Ordinal, firstSeq + i), m.Content,
            protector.Redact(tenant, m.Content))).ToArray();
        return
        [
            Array(NpgsqlDbType.Text, messages.Select(m => m.Run?.Value).ToArray()),
            Array(NpgsqlDbType.Integer, messages.Select(m => m.Step).ToArray()),
            Array(NpgsqlDbType.Integer, messages.Select(m => m.Ordinal).ToArray()),
            Array(NpgsqlDbType.Text, messages.Select(m => m.Role).ToArray()),
            Array(NpgsqlDbType.Text, messages.Select(m => m.AuthorAgent).ToArray()),
            Array(NpgsqlDbType.Bytea, content.Select(c => c.Envelope).ToArray()),
            Array(NpgsqlDbType.Bytea, content.Select(c => c.Sha256).ToArray()),
            Array(NpgsqlDbType.Integer, messages.Select(m => m.Tokens).ToArray()),
            Array(NpgsqlDbType.TimestampTz, messages.Select(m => Wire.Utc(m.CreatedAt)).ToArray()),
        ];
    }

    /// <summary>The types of <see cref="Messages"/>, for the call's casts.</summary>
    public static readonly string[] MessageTypes = ["text[]", "integer[]", "integer[]", "text[]", "text[]", "bytea[]", "bytea[]", "integer[]", "timestamptz[]"];

    /// <summary>A typed array parameter, so that an empty or all-null array has its type.</summary>
    public static NpgsqlParameter Array<T>(NpgsqlDbType type, T[] values) => new() { NpgsqlDbType = NpgsqlDbType.Array | type, Value = values };

    /// <summary>A typed parameter, so that a null has its type.</summary>
    public static NpgsqlParameter Typed(NpgsqlDbType type, object? value) => new() { NpgsqlDbType = type, Value = value ?? DBNull.Value };

    /// <summary>The text of a call of a function of the schema, with a cast for each argument.</summary>
    public static string Call(string function, params string[] types) =>
        $"SELECT * FROM prism_agents.{function}({string.Join(", ", types.Select((t, i) => $"${i + 1}::{t}"))})";

    private static (string? Text, JsonElement? Structured) Output(JsonElement value)
    {
        var text = value.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        JsonElement? structured = value.TryGetProperty("structured", out var s) && s.ValueKind != JsonValueKind.Null ? s.Clone() : null;
        return (text, structured);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string? Text(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static long? Long(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private static DateTimeOffset? Time(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Wire.At(r.GetDateTime(i));
}
