using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Planes.Http;

/// <summary>The run plane bound to Prism AI Workflow at an address (L06, sections 1, 2.2, 4 and 9): its API's routes (<c>/workflows</c>,
/// <c>/instances</c>, <c>/approvals</c>, <c>/events</c>, <c>/tenants</c>). The run's identifier is the start's idempotency key, as in process; the
/// API does not give the key back, so a pending item or an event read over HTTP names the instance as its run. An instance's result and start
/// context are not on the API's instance, and are null here.</summary>
public sealed class HttpRunPlane(PlaneTransport transport) : IRunPlane
{
    // Prism AI Workflow's permissions (its options' defaults), named in a refusal.
    private const string Approve = "prism.workflow.approve", Erase = "prism.workflow.erase", EraseTenant = "prism.workflow.erase-tenant";

    /// <summary>The page size of a read of an instance's history.</summary>
    private const int HistoryPage = 1000;

    /// <summary>The transport.</summary>
    public PlaneTransport Transport { get; } = transport ?? throw new ArgumentNullException(nameof(transport));

    /// <inheritdoc />
    public string Component => Components.Workflow;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => Transport.CheckAsync(ct);

    private static string Instance(string id) => $"instances/{Wire.Seg(id)}";

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> StartAsync(Principal by, FlowRunStart start, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(start);
        var body = new JsonObject
        {
            ["context"] = start.Context is { } context ? JsonNode.Parse(context.GetRawText()) : null,
            ["correlationId"] = start.CorrelationId,
            ["maxLifetime"] = start.MaxLifetime?.ToString("c", CultureInfo.InvariantCulture),
            ["claimImmediately"] = start.Interactive,
        };
        foreach (var empty in body.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            body.Remove(empty);
        }

        // The run's identifier is the idempotency key, as in the in-process binding: a start tried again is the same instance. The initiator is the
        // token's subject.
        var path = $"workflows/{Wire.Seg(start.Workflow)}/instances?version={Uri.EscapeDataString(start.Version)}";
        var instance = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Post, path, JsonElement.Parse(body.ToJsonString())), PlaneCallKind.Write, null, ct,
            idempotencyKey: start.Run.Value);
        return new FlowRunStarted(instance.Str("instanceId") ?? string.Empty, Duplicate: false);
    });

    /// <inheritdoc />
    public ValueTask<FlowRunInfo?> GetAsync(Principal by, string instanceId, CancellationToken ct) => Transport.CallAsync(async () =>
        await InstanceAsync(by, instanceId, ct) is { } instance ? ToStudio(instance) : null);

    private async Task<JsonElement?> InstanceAsync(Principal by, string instanceId, CancellationToken ct) =>
        await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, Instance(instanceId)), PlaneCallKind.Read, null, ct);

    internal static FlowRunInfo ToStudio(JsonElement instance) =>
        new(instance.Str("instanceId") ?? string.Empty, instance.Str("workflowName") ?? string.Empty, instance.Str("workflowVersion") ?? string.Empty, instance.Str("status") ?? string.Empty)
        {
            TerminalReason = instance.Str("terminalReason"),
            CreatedAt = instance.Time("createdAt") ?? default,
            CompletedAt = instance.Time("completedAt"),
        };

    /// <inheritdoc />
    public IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, string instanceId, long afterSequence, bool follow, CancellationToken ct) =>
        follow ? FollowAsync(by, instanceId, afterSequence, ct) : HistoryAsync(by, instanceId, afterSequence, ct);

    private async IAsyncEnumerable<ComponentEvent> HistoryAsync(Principal by, string instanceId, long afterSequence, [EnumeratorCancellation] CancellationToken ct)
    {
        _ = await InstanceAsync(by, instanceId, ct) ?? throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "There is no such instance."));
        var from = afterSequence + 1;
        while (true)
        {
            var path = $"{Instance(instanceId)}/events/history?from={from.ToString(CultureInfo.InvariantCulture)}&limit={HistoryPage.ToString(CultureInfo.InvariantCulture)}";
            var page = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Get, path), PlaneCallKind.Read, null, ct);
            var count = 0;
            var last = from - 1;
            foreach (var envelope in page.Items("items"))
            {
                count++;
                var sequence = envelope.Long("sequence") ?? 0;
                last = Math.Max(last, sequence);
                if (sequence <= afterSequence)
                {
                    continue;
                }

                var payload = envelope.Prop("payloadJson") is { ValueKind: JsonValueKind.String } text ? JsonElement.Parse(text.GetString()!) : envelope.Prop("payloadJson").Clone();
                yield return new ComponentEvent(envelope.Bool("isStreamOnly") ? null : sequence, envelope.Str("eventType") ?? string.Empty, envelope.Time("occurredAt") ?? default, payload)
                {
                    Run = new RunId(instanceId),
                };
            }

            if (count < HistoryPage)
            {
                yield break;
            }

            from = last + 1;
        }
    }

    private async IAsyncEnumerable<ComponentEvent> FollowAsync(Principal by, string instanceId, long afterSequence, [EnumeratorCancellation] CancellationToken ct)
    {
        using var response = await Transport.SendAsync(by, () =>
        {
            var request = PlaneTransport.Request(HttpMethod.Get, $"{Instance(instanceId)}/events");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (afterSequence > 0)
            {
                request.Headers.TryAddWithoutValidation("Last-Event-ID", afterSequence.ToString(CultureInfo.InvariantCulture));
            }

            return request;
        }, PlaneCallKind.Stream, null, ct);
        await Transport.EnsureAsync(response, null, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await foreach (var frame in ServerSentEvents.ReadAsync(stream, ct))
        {
            long? sequence = long.TryParse(frame.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
            if (sequence is { } at && at <= afterSequence)
            {
                continue;
            }

            var payload = frame.Data.Length == 0 ? default : JsonElement.Parse(frame.Data);

            // The frame carries no time of its own: the time of receipt stands in.
            yield return new ComponentEvent(sequence, frame.Event, Transport.Now, payload) { Run = new RunId(instanceId) };
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetRequestsAsync(Principal by, string instanceId, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var requests = await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, $"{Instance(instanceId)}/requests"), PlaneCallKind.Read, null, ct)
                       ?? throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "There is no such instance."));
        return (IReadOnlyList<PendingItem>)requests.Items("items").Where(r => r.Str("state") is null or "Pending").Select(r =>
        {
            var asked = r.Prop("request");
            return new PendingItem(r.Str("requestId") ?? string.Empty, PendingKind.Question, new RunId(instanceId), Component)
            {
                NodeId = asked.Str("nodeId") ?? r.Str("portId"),
                Request = asked.ValueKind == JsonValueKind.Undefined ? default : asked.Clone(),
                RaisedAt = r.Time("createdAt") ?? default,
            };
        }).ToList();
    });

    /// <inheritdoc />
    public ValueTask RespondAsync(Principal by, string instanceId, string requestId, JsonElement response, CancellationToken ct) => Transport.CallAsync(() =>
        Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Instance(instanceId)}/requests/{Wire.Seg(requestId)}/response",
            JsonElement.Parse(new JsonObject { ["response"] = JsonNode.Parse(response.GetRawText()) }.ToJsonString())), PlaneCallKind.Write, null, ct));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit, 1, 200).ToString(CultureInfo.InvariantCulture);
        var path = query.Run is { } run ? $"{Instance(run.Value)}/approvals" : $"approvals?limit={limit}";
        var approvals = await Transport.JsonOrNullAsync(by, () => PlaneTransport.Request(HttpMethod.Get, path), PlaneCallKind.Read, null, ct);
        var items = approvals is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : approvals?.Items("items") ?? [];
        return (IReadOnlyList<PendingItem>)items.Where(a => a.Str("state") is null or "Pending").Select(ToStudioApproval)
            .Where(p => query.Assignees is null || p.Assignees.Count == 0 || p.Assignees.Intersect(query.Assignees, StringComparer.Ordinal).Any())
            .OrderBy(p => p.RaisedAt).Take(query.Limit).ToList();
    });

    internal static PendingItem ToStudioApproval(JsonElement approval)
    {
        var instance = approval.Str("instanceId") ?? string.Empty;
        var request = new JsonObject
        {
            ["instanceId"] = instance,
            ["reason"] = approval.Str("reason"),
            ["requiredApprovers"] = approval.Long("requiredApprovers") ?? 1,
            ["allowModification"] = approval.Bool("allowModification"),
        };
        return new PendingItem(approval.Str("approvalId") ?? string.Empty, PendingKind.StepApproval, new RunId(instance.Length > 0 ? instance : "unknown"), Components.Workflow)
        {
            NodeId = approval.Str("executorId"),
            Request = JsonElement.Parse(request.ToJsonString()),
            Assignees = approval.Strings("assignees") ?? [],
            RaisedAt = approval.Time("createdAt") ?? default,
            ExpiresAt = approval.Time("expiresAt"),
            Policy = approval.Str("reason"),
            RequiredApprovers = (int)(approval.Long("requiredApprovers") ?? 1),
        };
    }

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, string approvalId, ApprovalDecision decision, CancellationToken ct) => Transport.CallAsync(() =>
    {
        ArgumentNullException.ThrowIfNull(decision);
        var body = new JsonObject
        {
            ["decision"] = decision.Verdict switch
            {
                ApprovalVerdict.Approve => "approve",
                ApprovalVerdict.Reject => "reject",
                _ => "approve_with_modification",
            },
            ["comment"] = decision.Reason,
            ["modifiedInput"] = decision.Modified is { } modified ? JsonNode.Parse(modified.GetRawText()) : null,
        };
        return Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"approvals/{Wire.Seg(approvalId)}/decision", JsonElement.Parse(body.ToJsonString())),
            PlaneCallKind.Write, Approve, ct);
    });

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "cancel", reason, ct);

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "suspend", reason, ct);

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "resume", reason, ct);

    private ValueTask Control(Principal by, string instanceId, string action, string? reason, CancellationToken ct, [CallerMemberName] string operation = "") =>
        Transport.CallAsync(() => Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Instance(instanceId)}/{action}", new { reason }), PlaneCallKind.Write, null, ct),
            operation);

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> RerunAsync(Principal by, string instanceId, bool fromLastCheckpoint, CancellationToken ct) => Transport.CallAsync(async () =>
    {
        var body = new { mode = fromLastCheckpoint ? "resume" : "restart", reason = "Rerun from Prism AI Studio." };
        var instance = await Transport.JsonAsync(by, () => PlaneTransport.Request(HttpMethod.Post, $"{Instance(instanceId)}/rerun", body), PlaneCallKind.Write, null, ct);
        return new FlowRunStarted(instance.Str("instanceId") ?? instanceId, Duplicate: false);
    });

    /// <inheritdoc />
    public ValueTask PublishEventAsync(Principal by, string topic, string? correlationKey, JsonElement payload, CancellationToken ct) => Transport.CallAsync(() =>
    {
        ArgumentException.ThrowIfNullOrEmpty(topic);
        var body = new JsonObject
        {
            ["topic"] = topic,
            ["payload"] = payload.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(payload.GetRawText()),
            ["correlationKey"] = correlationKey,
        };
        return Transport.ExecuteAsync(by, () => PlaneTransport.Request(HttpMethod.Post, "events", JsonElement.Parse(body.ToJsonString())), PlaneCallKind.Write, null, ct);
    });

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseInstanceAsync(Principal by, string instanceId, CancellationToken ct) =>
        EraseAsync(by, () => PlaneTransport.Request(HttpMethod.Delete, Instance(instanceId)), Erase, ct);

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, CancellationToken ct) =>
        EraseAsync(by, () => PlaneTransport.Request(HttpMethod.Delete, $"tenants/{Wire.Seg(by.Workspace.Value)}"), EraseTenant, ct);

    private ValueTask<ErasureReport> EraseAsync(Principal by, Func<HttpRequestMessage> make, string permission, CancellationToken ct, [CallerMemberName] string operation = "") =>
        Transport.CallAsync(async () =>
        {
            // Prism AI Workflow answers a caller without the permission with a refusal of its own; Studio's role map is checked first, as in process.
            if (!by.Permissions.Contains(permission))
            {
                throw ComponentProblems.Translate(Component, 403, null, permission);
            }

            var answer = await Transport.JsonAsync(by, make, PlaneCallKind.Write, permission, ct);
            return new ErasureReport(Component)
            {
                Removed = answer.Prop("removed") is { ValueKind: JsonValueKind.Object } removed
                    ? removed.EnumerateObject().Where(r => r.Value.ValueKind == JsonValueKind.Number).ToDictionary(r => r.Name, r => r.Value.GetInt64(), StringComparer.Ordinal)
                    : new Dictionary<string, long>(),
            };
        }, operation);
}
