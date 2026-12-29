using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Studio.Infrastructure.Audit;

namespace Prism.Studio.Planes.Http;

/// <summary>The agent plane bound to Prism-Agents at an address (L06, sections 1, 2.2, 4 and 9): its server's routes (<c>/agents-api</c> on its
/// reference host). What has no route is answered as L06, section 9 says: an audit record goes to the outbox that the runtime host delivers;
/// reading the audit chain, the sandbox and an MCP server's tool list are <c>studio.plane.unsupported</c>. Prism-Agents makes a run's identifier
/// itself over HTTP, so the run a start answers is the component's; Studio's own identifier travels as the start's idempotency key and in its metadata.</summary>
public sealed class HttpAgentPlane(PlaneTransport transport, IStudioAuditor? outbox = null) : IAgentPlane
{
    // Prism-Agents' permissions (its Permissions), named in a refusal.
    private const string RunsStart = "runs.start", RunsRead = "runs.read", RunsCancel = "runs.cancel", RunsSuspend = "runs.suspend", RunsAnswer = "runs.answer",
        ApprovalsDecide = "approvals.decide", SettingsRead = "settings.read", SettingsWrite = "settings.write", PolicyWrite = "policy.write",
        DataDelete = "data.delete", TenantsManage = "tenants.manage";

    /// <summary>How long a read of events that does not follow waits for more once it has reached the run's last known event.</summary>
    internal static TimeSpan CaughtUpWait { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a read of events that does not follow waits for the next event at all: the run's last known sequence is read before the
    /// stream, and the stream of a run that has ended may stay open, so a quiet stream ends the read.</summary>
    internal static TimeSpan IdleWait { get; set; } = TimeSpan.FromSeconds(2);

    private static readonly string[] WaitingStatuses = ["waitingForApproval", "waitingForInput"];

    /// <summary>The transport.</summary>
    public PlaneTransport Transport { get; } = transport ?? throw new ArgumentNullException(nameof(transport));

    /// <inheritdoc />
    public string Component => Components.Agents;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => Transport.CheckAsync(ct);

    private static string Admin(Principal by) => $"admin/tenants/{Wire.Seg(by.Workspace.Value)}";

    private static string Run(RunId run) => $"runs/{Wire.Seg(run.Value)}";

    /// <inheritdoc />
    public ValueTask EnsureTenantAsync(Principal by, CancellationToken ct) => Transport.CallAsync(() =>
        Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, Admin(by), new { displayName = by.Workspace.Value }), PlaneCallKind.Write, TenantsManage, ct,
            idempotencyKey: "tenant:" + by.Workspace.Value));

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> GetTenantSettingsAsync(Principal by, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var (settings, version) = await ReadSettingsAsync(by, ct);
        return new Versioned<AgentTenantSettings>(ToStudio(settings), version);
    });

    private async Task<(JsonObject Settings, int Version)> ReadSettingsAsync(Principal by, CancellationToken ct)
    {
        var document = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, "tenant/settings"), PlaneCallKind.Read, SettingsRead, ct);
        var settings = document.Prop("settings") is { ValueKind: JsonValueKind.Object } s ? JsonNode.Parse(s.GetRawText())!.AsObject() : [];
        return (settings, (int)(document.Long("version") ?? 0));
    }

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> UpdateTenantSettingsAsync(Principal by, AgentTenantSettings settings, int expectedVersion, CancellationToken ct) =>
        Transport.CallAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(settings);
            var (current, _) = await ReadSettingsAsync(by, ct);
            var merged = Merge(settings, current);
            var body = new JsonObject { ["version"] = expectedVersion, ["settings"] = merged };
            var answer = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Put, "tenant/settings", JsonElement.Parse(body.ToJsonString())),
                PlaneCallKind.Write, SettingsWrite, ct);
            var written = answer.Prop("settings") is { ValueKind: JsonValueKind.Object } s ? JsonNode.Parse(s.GetRawText())!.AsObject() : merged;
            return new Versioned<AgentTenantSettings>(ToStudio(written), (int)(answer.Long("version") ?? (expectedVersion + 1)));
        });

    /// <inheritdoc />
    public ValueTask UpdateApprovalPolicyAsync(Principal by, AgentApprovalPolicy policy, CancellationToken ct) => Transport.CallAsync(() =>
    {
        ArgumentNullException.ThrowIfNull(policy);
        return Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Put, "tenant/approval-policy", JsonElement.Parse(Policy(policy).ToJsonString())),
            PlaneCallKind.Write, PolicyWrite, ct);
    });

    /// <inheritdoc />
    public ValueTask<AgentRunStarted> StartRunAsync(Principal by, AgentRunStart start, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(start);

        // The route takes the text of user and assistant messages; the run's user is the token's subject, and its limits are the agent's.
        var body = new JsonObject
        {
            ["input"] = new JsonArray([.. start.Input.Where(m => m.Role == ChatRole.User || m.Role == ChatRole.Assistant)
                .Select(m => (JsonNode)new JsonObject { ["role"] = m.Role == ChatRole.Assistant ? "assistant" : "user", ["text"] = m.Text })]),
            ["session"] = start.Session,
            ["agentVersion"] = start.Version,
            ["metadata"] = new JsonObject([.. start.Metadata.Append(KeyValuePair.Create("prism.studio.run", start.Run.Value))
                .Select(m => KeyValuePair.Create(m.Key, (JsonNode?)JsonValue.Create(m.Value)))]),
            ["dryRun"] = start.DryRun ? true : null,
        };

        // Studio's run identifier is the idempotency key unless the caller gives one, so that a start tried again makes one run.
        var answer = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"agents/{Wire.Seg(start.Agent)}/runs", JsonElement.Parse(body.ToJsonString())),
            PlaneCallKind.Write, RunsStart, ct, idempotencyKey: start.IdempotencyKey ?? start.Run.Value);
        return new AgentRunStarted(answer.Str("run") is { Length: > 0 } run ? new RunId(run) : start.Run, answer.Str("session") ?? string.Empty);
    });

    /// <inheritdoc />
    public ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        if (await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, Run(run)), PlaneCallKind.Read, RunsRead, ct) is not { } record)
        {
            return null;
        }

        var status = Wire.Pascal(record.Str("status"));
        var pending = status is "WaitingForApproval" or "WaitingForInput" ? await PendingAsync(by, run, record.Time("statusAt") ?? default, ct) : [];
        return (AgentRunInfo?)new AgentRunInfo(run, status, record.Time("statusAt") ?? default, record.Long("projectedSequence") ?? 0)
        {
            Pending = pending,
            Output = record.Str("output"),
            StructuredOutput = record.Prop("structuredOutput") is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured ? structured.Clone() : null,
            Cost = record.Dec("cost"),
        };
    });

    /// <inheritdoc />
    public ValueTask<AgentRunRecord?> GetRunRecordAsync(Principal by, RunId run, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        if (await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, Run(run)), PlaneCallKind.Read, RunsRead, ct) is not { } record)
        {
            return null;
        }

        var status = Wire.Pascal(record.Str("status"));
        JsonElement result = default;
        if (status is "Completed" or "Failed" or "Cancelled")
        {
            try
            {
                result = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Run(run)}/result"), PlaneCallKind.Read, RunsRead, ct);
            }
            catch (PlaneException failure) when (failure.Error.Code is "run.not_ended")
            {
                // Ended in the record and not yet in the journal: the result comes with the next read.
            }
        }

        var error = record.Prop("error");
        return (AgentRunRecord?)new AgentRunRecord(run, record.Str("agentName") ?? string.Empty, status)
        {
            AgentVersion = record.Str("agentVersion"),
            ParentRun = record.Str("parentRun") is { Length: > 0 } parent ? new RunId(parent) : null,
            ToolCalls = ToolCalls(result),
            Sources = [.. result.Items("sources").Select(s => new AgentSourceRecord((int)(s.Long("number") ?? 0), s.Str("document") ?? string.Empty)
            {
                Dataset = s.Str("dataset"),
                DocumentName = s.Str("documentName"),
                Pages = s.Items("pages").Where(p => p.ValueKind == JsonValueKind.Number).Select(p => p.GetInt32()).ToList(),
                Score = s.Prop("score") is { ValueKind: JsonValueKind.Number } score ? score.GetDouble() : 0,
                Step = (int)(s.Long("step") ?? 0),
                Origin = s.Str("origin"),
                Chunk = s.Str("chunk"),
                Positions = s.Prop("positions") is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } positions ? positions.Clone() : null,
            })],
            Error = error.ValueKind == JsonValueKind.Object
                ? new AgentRunError(error.Str("code") ?? "run.failed", error.Str("message") ?? string.Empty, error.Bool("retryable"))
                : null,
            DryRun = record.Bool("dryRun"),
            InputTokens = record.Long("inputTokens") ?? 0,
            OutputTokens = record.Long("outputTokens") ?? 0,
            Cost = record.Dec("cost"),
            Currency = record.Str("currency"),
            StartedAt = record.Time("startedAt") ?? record.Time("createdAt") ?? default,
            FinishedAt = record.Time("finishedAt"),
        };
    });

    // The tool calls of a run, from its messages: each call with the result that answered it. Over HTTP Prism-Agents gives no list of its own.
    private static List<AgentToolCallRecord> ToolCalls(JsonElement result)
    {
        var calls = new List<AgentToolCallRecord>();
        var results = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var step = 0;
        foreach (var message in result.Items("messages"))
        {
            foreach (var content in message.Items("contents"))
            {
                if (content.Str("$type") == "functionResult" && content.Str("callId") is { } answered)
                {
                    results[answered] = content.Prop("result");
                }
            }
        }

        foreach (var message in result.Items("messages"))
        {
            var called = false;
            foreach (var content in message.Items("contents").Where(c => c.Str("$type") == "functionCall"))
            {
                var id = content.Str("callId") ?? string.Empty;
                called = true;
                calls.Add(new AgentToolCallRecord(step + 1, id, content.Str("name") ?? string.Empty)
                {
                    Arguments = content.Prop("arguments") is { ValueKind: JsonValueKind.Object } arguments ? arguments.Clone() : null,
                    Result = results.TryGetValue(id, out var answer) && answer.ValueKind != JsonValueKind.Undefined ? answer.Clone() : null,
                    State = results.ContainsKey(id) ? "Completed" : "Started",
                });
            }

            if (called)
            {
                step++;
            }
        }

        return calls;
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree, CancellationToken ct) =>
        ReadEventsCoreAsync(by, run, afterSequence, follow, ct);

    private async IAsyncEnumerable<ComponentEvent> ReadEventsCoreAsync(Principal by, RunId run, long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        // The run is read first as the principal, so that a run of another workspace, or one they may not read, is refused as the component
        // refuses it, and so that a read that does not follow knows where the run's events end now. Over HTTP the stream is the run's own: a child
        // run's events are read by its own identifier.
        var info = await GetRunAsync(by, run, ct) ?? throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "There is no such run."));
        var terminal = info.Status is "Completed" or "Failed" or "Cancelled";
        if (!follow && !terminal && info.LastSequence <= afterSequence)
        {
            yield break;
        }

        using var response = await Transport.SendAsync(by, () =>
        {
            var request = PlaneTransport.Request(HttpMethod.Get, $"{Run(run)}/events?after={afterSequence.ToString(CultureInfo.InvariantCulture)}");
            request.Headers.Accept.ParseAdd("text/event-stream");
            return request;
        }, PlaneCallKind.Stream, null, ct);
        await Transport.EnsureAsync(response, RunsRead, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var frames = ServerSentEvents.ReadAsync(stream, stop.Token).GetAsyncEnumerator(stop.Token);
        try
        {
            var caughtUp = false;
            while (true)
            {
                SseFrame frame;
                try
                {
                    if (!follow)
                    {
                        stop.CancelAfter(caughtUp ? CaughtUpWait : IdleWait);
                    }

                    if (!await frames.MoveNextAsync())
                    {
                        yield break;
                    }

                    frame = frames.Current;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Nothing more arrived in the wait after the last known event: a read that does not follow ends here.
                    yield break;
                }

                if (frame.Event == "error")
                {
                    throw ComponentProblems.Translate(Component, 502, frame.Data, RunsRead);
                }

                var payload = JsonElement.Parse(frame.Data);
                long? sequence = long.TryParse(frame.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
                var item = new ComponentEvent(sequence, payload.Str("type") ?? frame.Event, payload.Time("at") ?? default, payload)
                {
                    Run = payload.Str("run") is { Length: > 0 } of ? new RunId(of) : run,
                };
                yield return item;
                if (!follow && ((sequence is { } at && at >= info.LastSequence) || IsTerminal(item.Type)))
                {
                    caughtUp = true;
                }
            }
        }
        finally
        {
            await frames.DisposeAsync();
        }
    }

    private static bool IsTerminal(string type) => type is "run.completed" or "run.failed" or "run.cancelled";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        if (await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, Run(run)), PlaneCallKind.Read, RunsRead, ct) is not { } record)
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "There is no such run."));
        }

        return await PendingAsync(by, run, record.Time("statusAt") ?? default, ct);
    });

    private async Task<IReadOnlyList<PendingItem>> PendingAsync(Principal by, RunId run, DateTimeOffset raisedAt, CancellationToken ct)
    {
        var pending = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Run(run)}/pending"), PlaneCallKind.Read, RunsRead, ct);
        return pending.Items("items").Select(p => ToStudio(p, run, raisedAt)).ToList();
    }

    internal static PendingItem ToStudio(JsonElement pending, RunId run, DateTimeOffset raisedAt)
    {
        var approval = pending.Prop("approval");
        var request = new JsonObject
        {
            ["step"] = pending.Long("step"),
            ["callId"] = pending.Str("callId"),
            ["tool"] = pending.Str("tool"),
            ["question"] = pending.Str("question"),
            ["answerSchema"] = pending.Prop("answerSchema") is { ValueKind: JsonValueKind.Object } schema ? JsonNode.Parse(schema.GetRawText()) : null,
            ["subject"] = approval.Str("subject"),
            ["reason"] = approval.Str("reason"),
        };
        foreach (var empty in request.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            request.Remove(empty);
        }

        var approvers = approval.Prop("approvers");
        return new PendingItem(pending.Str("requestId") ?? string.Empty, pending.Str("kind") == "approval" ? PendingKind.ToolApproval : PendingKind.Question,
            pending.Str("run") is { Length: > 0 } child ? new RunId(child) : run, Components.Agents)
        {
            Request = JsonElement.Parse(request.ToJsonString()),
            Assignees = approvers.Strings("assignees") ?? [],
            RaisedAt = raisedAt,
            ExpiresAt = pending.Time("expiresAt") ?? approval.Time("expiresAt"),
            Policy = approval.Str("rule"),
            RequiredApprovers = (int)(approvers.Long("requiredApprovers") ?? 1),
        };
    }

    /// <inheritdoc />
    public ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement answer, CancellationToken ct) => Transport.CallAsync(() =>
        Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Run(run)}/inputs/{Wire.Seg(requestId)}",
            JsonElement.Parse(new JsonObject { ["answer"] = JsonNode.Parse(answer.GetRawText()) }.ToJsonString())), PlaneCallKind.Write, RunsAnswer, ct));

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, RunId run, string requestId, ApprovalDecision decision, CancellationToken ct) => Transport.CallAsync(() =>
    {
        ArgumentNullException.ThrowIfNull(decision);
        var body = new JsonObject
        {
            ["decision"] = decision.Verdict == ApprovalVerdict.Reject ? "reject" : "approve",
            ["reason"] = decision.Reason,
        };
        if (decision.Verdict == ApprovalVerdict.ApproveWithModification)
        {
            body["arguments"] = decision.Modified is { } modified ? JsonNode.Parse(modified.GetRawText())
                : throw new PlaneException(new Error("studio.plane.invalid_request", "An approval with modification carries the modified arguments.", ErrorKind.Validation));
        }

        // The decider is the token's subject, and their groups reach Prism-Agents in the token.
        return Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Run(run)}/approvals/{Wire.Seg(requestId)}", JsonElement.Parse(body.ToJsonString())),
            PlaneCallKind.Write, ApprovalsDecide, ct);
    });

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "cancel", reason, RunsCancel, ct);

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "suspend", reason, RunsSuspend, ct);

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "resume", reason, RunsSuspend, ct);

    private ValueTask Control(Principal by, RunId run, string action, string? reason, string permission, CancellationToken ct, [CallerMemberName] string operation = "") =>
        Transport.CallAsync(() => Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Run(run)}/{action}", new { reason }), PlaneCallKind.Write, permission, ct),
            operation);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        IEnumerable<PendingItem> items;
        if (query.Run is { } one)
        {
            items = await GetRunAsync(by, one, ct) is { } info ? info.Pending : [];
        }
        else
        {
            var limit = Math.Clamp(query.Limit, 1, 200).ToString(CultureInfo.InvariantCulture);
            try
            {
                var queue = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"approvals?limit={limit}"), PlaneCallKind.Read, RunsRead, ct);
                items = queue.Items("items").Select(Queued).ToList();
            }
            catch (PlaneException unsupported) when (unsupported.Error.Code == StudioErrors.PlaneUnsupported)
            {
                // A host without an approval queue: the waiting runs, each read for what it waits for.
                var found = new List<PendingItem>();
                foreach (var status in WaitingStatuses)
                {
                    var page = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"runs?status={status}&limit={limit}"), PlaneCallKind.Read, RunsRead, ct);
                    foreach (var record in page.Items("items"))
                    {
                        var run = new RunId(record.Str("id")!);
                        found.AddRange(await PendingAsync(by, run, record.Time("statusAt") ?? default, ct));
                    }
                }

                items = found;
            }
        }

        return (IReadOnlyList<PendingItem>)items
            .Where(p => query.Assignees is null || p.Assignees.Count == 0 || p.Assignees.Intersect(query.Assignees, StringComparer.Ordinal).Any())
            .OrderBy(i => i.RaisedAt).Take(query.Limit).ToList();
    });

    private static PendingItem Queued(JsonElement item)
    {
        var request = new JsonObject
        {
            ["step"] = item.Long("step"),
            ["callId"] = item.Str("callId"),
            ["tool"] = item.Str("tool"),
            ["subject"] = item.Str("subject"),
            ["reason"] = item.Str("reason"),
        };
        return new PendingItem(item.Str("requestId") ?? string.Empty, PendingKind.ToolApproval, new RunId(item.Str("run")!), Components.Agents)
        {
            Request = JsonElement.Parse(request.ToJsonString()),
            Assignees = item.Strings("assignees") ?? [],
            RaisedAt = item.Time("raisedAt") ?? default,
            ExpiresAt = item.Time("expiresAt"),
            Policy = item.Str("rule"),
            RequiredApprovers = (int)(item.Long("requiredApprovers") ?? 1),
            SeparateFrom = item.Bool("separateFromRequester") ? item.Str("requestedFor") : null,
        };
    }

    /// <inheritdoc />
    public ValueTask WriteAuditAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Prism-Agents has no route that takes audit records (L06, section 9): the record goes to the outbox, which the runtime host delivers.
        var auditor = outbox ?? throw Unsupported("Prism-Agents has no route that takes audit records, and this host has no audit outbox.");
        await auditor.RecordAsync(workspace, entry, ct);
    });

    /// <inheritdoc />
    public ValueTask<AuditPage> QueryAuditAsync(Principal by, AuditQuery query, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route that reads the audit chain; it is read where the agent plane is in process.");

    /// <inheritdoc />
    public ValueTask<AuditVerification> VerifyAuditAsync(Principal by, AuditRange range, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route that verifies the audit chain; it is verified where the agent plane is in process.");

    /// <inheritdoc />
    public ValueTask ExportAuditAsync(Principal by, AuditRange range, Stream destination, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route that exports the audit chain; it is exported where the agent plane is in process.");

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteSessionAsync(Principal by, string agentSession, CancellationToken ct) => Operation(by,
        () => PlaneTransport.Request(HttpMethod.Delete, $"sessions/{Wire.Seg(agentSession)}"), DataDelete, ct);

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteUserDataAsync(Principal by, string subject, CancellationToken ct) => Operation(by,
        () => PlaneTransport.Request(HttpMethod.Delete, $"users/{Wire.Seg(subject)}/data"), DataDelete, ct);

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteTenantAsync(Principal by, CancellationToken ct) => Operation(by,
        () => PlaneTransport.Request(HttpMethod.Post, $"{Admin(by)}/deletion"), TenantsManage, ct);

    private ValueTask<OperationRef> Operation(Principal by, Func<HttpRequestMessage> make, string permission, CancellationToken ct, [CallerMemberName] string operation = "") =>
        Transport.CallAsync(async () =>
        {
            var answer = await Transport.JsonAsync(by, make, PlaneCallKind.Write, permission, ct);
            return new OperationRef(Component, answer.Str("operation") ?? string.Empty);
        }, operation);

    /// <inheritdoc />
    public ValueTask SuspendTenantAsync(Principal by, string reason, CancellationToken ct) => Transport.CallAsync(() =>
        Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Admin(by)}/suspend", new { reason }), PlaneCallKind.Write, TenantsManage, ct));

    /// <inheritdoc />
    public ValueTask ResumeTenantAsync(Principal by, CancellationToken ct) => Transport.CallAsync(() =>
        Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Admin(by)}/resume"), PlaneCallKind.Write, TenantsManage, ct));

    /// <inheritdoc />
    public ValueTask<OperationRef?> GetOperationAsync(Principal by, string operation, CancellationToken ct) => Transport.CallAsync(async () =>
        await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Admin(by)}/operations/{Wire.Seg(operation)}"), PlaneCallKind.Read, TenantsManage, ct)
            is { } record
            ? new OperationRef(Component, operation) { State = Wire.Pascal(record.Str("state")) }
            : null);

    /// <inheritdoc />
    public ValueTask<SandboxProbeResult> ProbeSandboxAsync(Principal by, Plans.SandboxPlan sandbox, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route of its sandbox; the sandbox is tried only where the runtime is in process.");

    /// <inheritdoc />
    public ValueTask<SandboxRunResult> RunInSandboxAsync(Principal by, Plans.SandboxPlan sandbox, SandboxRunRequest request, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route of its sandbox; the sandbox is tried only where the runtime is in process.");

    /// <inheritdoc />
    public ValueTask<McpToolList> ListMcpToolsAsync(Principal by, AgentMcpServer server, CancellationToken ct) =>
        throw Unsupported("Prism-Agents has no route that lists an MCP server's tools; they are listed where the agent plane is in process.");

    private static PlaneException Unsupported(string why) => new(StudioErrors.Create(StudioErrors.PlaneUnsupported, why) with
    {
        Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = Components.Agents, ["binding"] = "http" },
    });

    /// <summary>Prism-Agents' settings document (camel case, enumerations in camel case) as Studio projects it.</summary>
    internal static AgentTenantSettings ToStudio(JsonObject settings)
    {
        var root = JsonElement.Parse(settings.ToJsonString());
        var tools = root.Prop("tools");
        var sandbox = root.Prop("sandbox");
        var limits = sandbox.Prop("limits");
        var rag = root.Prop("prismRag");
        var ceiling = root.Prop("limitCeiling");
        return new AgentTenantSettings
        {
            LimitCeiling = ceiling.ValueKind == JsonValueKind.Object
                ? new Canvas.LimitSettings
                {
                    MaxSteps = (int?)ceiling.Long("maxSteps"),
                    MaxTokens = ceiling.Long("maxTokens"),
                    MaxCost = ceiling.Dec("maxCost"),
                    MaxActiveTime = ceiling.Span("maxActiveTime"),
                    MaxDepth = (int?)ceiling.Long("maxDepth"),
                    MaxAgents = (int?)ceiling.Long("maxAgents"),
                }
                : null,
            Tools = new AgentToolPolicy
            {
                Allowed = tools.Strings("allowed"),
                MaxRisk = tools.Str("maxRisk") is { } risk ? Wire.Pascal(risk) : "Destructive",
                HostedTools = (tools.Strings("hostedTools") ?? []).Select(Wire.Pascal).ToList(),
                McpServers = tools.Items("mcpServers").Select(m => new AgentMcpServer(m.Str("name") ?? string.Empty, new Uri(m.Str("url") ?? "http://invalid/"))
                {
                    Headers = m.Prop("headers") is { ValueKind: JsonValueKind.Object } headers
                        ? headers.EnumerateObject().ToDictionary(h => h.Name, h => h.Value.ToString(), StringComparer.Ordinal)
                        : new Dictionary<string, string>(),
                    DefaultRisk = m.Str("defaultRisk") is { } r ? Wire.Pascal(r) : "Destructive",
                    AllowedTools = m.Strings("allowedTools"),
                    PinnedToolsHash = m.Str("pinnedToolsHash"),
                }).ToList(),
                HttpFetchHosts = tools.Strings("httpFetchHosts"),
            },
            CaptureContent = root.Bool("captureContent"),
            Sandbox = new AgentSandboxPolicy
            {
                MinimumIsolation = sandbox.Str("minimumIsolation") is { } isolation ? Wire.Pascal(isolation) : null,
                Processors = limits.Prop("processors") is { ValueKind: JsonValueKind.Number } processors ? processors.GetDouble() : null,
                MemoryBytes = limits.Long("memoryBytes"),
                WallClock = limits.Span("wallClock"),
                OutputBytes = limits.Long("outputBytes"),
                NetworkDestinations = sandbox.Prop("networkDestinations") is { ValueKind: JsonValueKind.Array } destinations
                    ? destinations.EnumerateArray().Select(d => d.ValueKind == JsonValueKind.String ? d.GetString()! : $"{d.Str("host")}:{d.Long("port")}").ToList()
                    : null,
            },
            Retention = new AgentRetention(root.Prop("retention").Span("runs"), root.Prop("retention").Span("sessions")),
            Approvals = new AgentApprovalPolicy
            {
                Rules = root.Prop("approvals").Items("rules").Select(r => new AgentApprovalRule(r.Str("subject") ?? string.Empty)
                {
                    Mode = r.Str("mode") is { } mode ? Wire.Pascal(mode) : "RequireApproval",
                    Assignees = r.Strings("assignees") ?? [],
                    RequiredApprovers = (int?)r.Long("requiredApprovers"),
                    ExpiresAfter = r.Span("expiresAfter"),
                }).ToList(),
            },
            PrismRag = new AgentPrismRagSettings
            {
                Endpoint = rag.Str("endpoint") is { } endpoint && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri : null,
                Workspace = rag.Str("workspace"),
                Credential = rag.Str("credential"),
                AllowServiceIdentity = rag.Bool("allowServiceIdentity"),
                Datasets = rag.Strings("datasets"),
                Timeout = rag.Span("timeout"),
            },
            AllowUriInput = root.Bool("allowUriInput"),
        };
    }

    /// <summary>Studio's fields over the current document: every field Studio does not project is kept (L06, section 5).</summary>
    internal static JsonObject Merge(AgentTenantSettings settings, JsonObject current)
    {
        var document = current.DeepClone().AsObject();
        if (settings.LimitCeiling is { } ceiling)
        {
            var value = (current["limitCeiling"] as JsonObject)?.DeepClone().AsObject() ?? [];
            Set(value, "maxSteps", ceiling.MaxSteps);
            Set(value, "maxTokens", ceiling.MaxTokens);
            Set(value, "maxCost", ceiling.MaxCost);
            Set(value, "maxActiveTime", ceiling.MaxActiveTime?.ToString("c", CultureInfo.InvariantCulture));
            Set(value, "maxDepth", ceiling.MaxDepth);
            Set(value, "maxAgents", ceiling.MaxAgents);
            document["limitCeiling"] = value;
        }
        else
        {
            document["limitCeiling"] = null;
        }

        var tools = (current["tools"] as JsonObject)?.DeepClone().AsObject() ?? [];
        tools["allowed"] = Array(settings.Tools.Allowed);
        tools["maxRisk"] = Camel(settings.Tools.MaxRisk);
        tools["hostedTools"] = new JsonArray([.. settings.Tools.HostedTools.Select(h => (JsonNode)Camel(h))]);
        tools["mcpServers"] = new JsonArray([.. settings.Tools.McpServers.Select(m => (JsonNode)new JsonObject
        {
            ["name"] = m.Name,
            ["url"] = m.Url.ToString(),
            ["headers"] = new JsonObject(m.Headers.Select(h => KeyValuePair.Create(h.Key, (JsonNode?)JsonValue.Create(h.Value)))),
            ["defaultRisk"] = Camel(m.DefaultRisk),
            ["allowedTools"] = Array(m.AllowedTools),
            ["pinnedToolsHash"] = m.PinnedToolsHash,
        })]);
        tools["httpFetchHosts"] = Array(settings.Tools.HttpFetchHosts);
        document["tools"] = tools;
        document["captureContent"] = settings.CaptureContent;

        var sandbox = (current["sandbox"] as JsonObject)?.DeepClone().AsObject() ?? [];
        sandbox["minimumIsolation"] = settings.Sandbox.MinimumIsolation is { } isolation ? Camel(isolation) : null;
        if (settings.Sandbox is { Processors: null, MemoryBytes: null, WallClock: null, OutputBytes: null })
        {
            sandbox["limits"] = null;
        }
        else
        {
            var limits = (current["sandbox"]?["limits"] as JsonObject)?.DeepClone().AsObject() ?? [];
            Set(limits, "processors", settings.Sandbox.Processors);
            Set(limits, "memoryBytes", settings.Sandbox.MemoryBytes);
            Set(limits, "wallClock", settings.Sandbox.WallClock?.ToString("c", CultureInfo.InvariantCulture));
            Set(limits, "outputBytes", settings.Sandbox.OutputBytes);
            sandbox["limits"] = limits;
        }

        sandbox["networkDestinations"] = settings.Sandbox.NetworkDestinations is { } destinations
            ? new JsonArray([.. destinations.Select(d =>
            {
                var colon = d.LastIndexOf(':');
                return (JsonNode)new JsonObject
                {
                    ["host"] = colon > 0 ? d[..colon] : d,
                    ["port"] = colon > 0 && int.TryParse(d[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : 0,
                };
            })])
            : null;
        document["sandbox"] = sandbox;

        var retention = (current["retention"] as JsonObject)?.DeepClone().AsObject() ?? [];
        retention["runs"] = settings.Retention.Runs?.ToString("c", CultureInfo.InvariantCulture);
        retention["sessions"] = settings.Retention.Sessions?.ToString("c", CultureInfo.InvariantCulture);
        document["retention"] = retention;
        document["approvals"] = Policy(settings.Approvals);

        var rag = (current["prismRag"] as JsonObject)?.DeepClone().AsObject() ?? [];
        rag["endpoint"] = settings.PrismRag.Endpoint?.ToString();
        rag["workspace"] = settings.PrismRag.Workspace;
        rag["credential"] = settings.PrismRag.Credential;
        rag["allowServiceIdentity"] = settings.PrismRag.AllowServiceIdentity;
        rag["datasets"] = Array(settings.PrismRag.Datasets);
        rag["timeout"] = settings.PrismRag.Timeout?.ToString("c", CultureInfo.InvariantCulture);
        document["prismRag"] = rag;
        document["allowUriInput"] = settings.AllowUriInput;
        return document;
    }

    private static JsonObject Policy(AgentApprovalPolicy policy) => new()
    {
        ["rules"] = new JsonArray([.. policy.Rules.Select(r => (JsonNode)new JsonObject
        {
            ["subject"] = r.Subject,
            ["mode"] = Camel(r.Mode),
            ["assignees"] = new JsonArray([.. r.Assignees.Select(a => (JsonNode)a)]),
            ["requiredApprovers"] = r.RequiredApprovers,
            ["expiresAfter"] = r.ExpiresAfter?.ToString("c", CultureInfo.InvariantCulture),
        })]),
    };

    private static void Set(JsonObject target, string name, JsonNode? value)
    {
        if (value is not null)
        {
            target[name] = value;
        }
    }

    private static JsonArray? Array(IReadOnlyList<string>? values) => values is null ? null : new JsonArray([.. values.Select(v => (JsonNode)v)]);

    private static string Camel(string value) => string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];
}
