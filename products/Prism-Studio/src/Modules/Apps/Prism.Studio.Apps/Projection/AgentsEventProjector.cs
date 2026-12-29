using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Projection;

/// <summary>How a run ended, from the component's record of it: the final text and the structured answer.</summary>
public sealed record RunOutcome(string? Text, JsonElement? Structured, decimal? Cost)
{
    /// <summary>The turn's citations, where the run's knowledge retrieved passages (T10.5; L07, section 5).</summary>
    public Running.TurnCitation? Citations { get; init; }
}

/// <summary>Who reads a projection and from where (L07, sections 4.3 and 4.4).</summary>
public sealed record ProjectionContext
{
    /// <summary>Whether the caller may read the run's content: deltas, the final text, questions and reasons.</summary>
    public bool CanReadContent { get; init; } = true;

    /// <summary>The identifier of the last event the caller has, from <c>Last-Event-ID</c>; null from the start.</summary>
    public string? LastEventId { get; init; }

    /// <summary>The run's outcome, read when the run completes.</summary>
    public Func<CancellationToken, ValueTask<RunOutcome?>>? Outcome { get; init; }

    /// <summary>Whether events meant for the follower alone are given, such as a flow's conversation variables (T7.6); never to a client.</summary>
    public bool IncludeInternal { get; init; }
}

/// <summary>Projects a run's component events into Studio events.</summary>
public interface IEventProjector
{
    /// <summary>The Studio events of a run, read from the component's first event; those up to the context's last event are rebuilt without being
    /// emitted.</summary>
    IAsyncEnumerable<StudioEvent> Project(IAsyncEnumerable<ComponentEvent> source, ProjectionContext context, CancellationToken ct);
}

/// <summary>The projection of Prism-Agents' events (T3.3; L07, sections 4.1, 4.3, 4.4 and 5): a pure function of the run's events and the caller,
/// with no state between connections. What it accumulates (usage, the text of the answer in progress) it rebuilds from the run's events.</summary>
public sealed class AgentsEventProjector : IEventProjector
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A resume point: the sequence and index of an event's identifier.</summary>
    public readonly record struct Position(long Sequence, int Index)
    {
        /// <summary>Reads <c>&lt;sequence&gt;.&lt;index&gt;</c>; null for text that is not one.</summary>
        public static Position? Parse(string? id)
        {
            if (id is null || id.Split('.') is not [var sequence, var index]
                || !long.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var s) || !int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
            {
                return null;
            }

            return new Position(s, i);
        }

        /// <summary>Whether a derived event comes after this point.</summary>
        public bool Before(long sequence, int index) => sequence > Sequence || (sequence == Sequence && index > Index);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StudioEvent> Project(IAsyncEnumerable<ComponentEvent> source, ProjectionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        var resume = Position.Parse(context.LastEventId);
        var passed = resume is null;
        // The text of the step in progress: the answer when the run completes without an outcome, and the snapshot of a reconnection inside the step.
        var partial = new System.Text.StringBuilder();
        var stepOpen = false;
        await foreach (var item in source.WithCancellation(ct))
        {
            if (item.Sequence is not { } sequence)
            {
                // A delta: kept for a snapshot, and emitted once the resume point is passed.
                if (item.Type == "content.delta")
                {
                    partial.Append(Text(item.Payload, "text"));
                }

                if (passed && context.CanReadContent && item.Type is "content.delta" or "reasoning.delta")
                {
                    yield return new StudioEvent(string.Empty, item.Type, Data(new { text = Text(item.Payload, "text") }));
                }

                continue;
            }

            if (item.Type == "step.started")
            {
                partial.Clear();
            }

            stepOpen = item.Type switch
            {
                "step.started" => true,
                "step.completed" or "run.completed" or "run.failed" or "run.cancelled" => false,
                _ => stepOpen,
            };
            var derived = await DeriveAsync(item, context, partial.ToString(), ct);
            if (!passed && sequence >= resume!.Value.Sequence)
            {
                passed = true;
                if (context.CanReadContent && stepOpen && partial.Length > 0)
                {
                    yield return new StudioEvent(string.Empty, "message.snapshot", Data(new { text = partial.ToString() }));
                }
            }

            for (var index = 0; index < derived.Count; index++)
            {
                if (resume is null || resume.Value.Before(sequence, index))
                {
                    var (type, data) = derived[index];
                    yield return new StudioEvent($"{sequence.ToString(CultureInfo.InvariantCulture)}.{index.ToString(CultureInfo.InvariantCulture)}", type, data);
                }
            }
        }
    }

    // The Studio events one component event gives, in order (L07, section 4.1).
    private static async ValueTask<List<(string Type, JsonElement Data)>> DeriveAsync(ComponentEvent item, ProjectionContext context, string partial, CancellationToken ct)
    {
        var p = item.Payload;
        var content = context.CanReadContent;
        switch (item.Type)
        {
            case "run.started":
                return [("run.started", Data(new { runId = item.Run?.Value, version = Text(p, "agentVersion") }))];
            case "run.resumed":
                return [("run.resumed", Data(new { runId = item.Run?.Value, reason = content ? Text(p, "reason") : null }))];
            case "run.suspended":
                return [("run.suspended", Data(new { reason = content ? Text(p, "reason") : null }))];
            case "step.started" or "step.completed":
                return [(item.Type == "step.started" ? "node.started" : "node.completed", Data(new { nodeId = Text(p, "agent"), step = Number(p, "step") }))];
            case "tool.started":
                return [("tool.started", Data(new { toolCallId = Text(p, "callId"), name = Text(p, "tool"), status = "started" }))];
            case "tool.completed":
                return [("tool.completed", Data(new
                {
                    toolCallId = Text(p, "callId"), name = Text(p, "tool"), status = Text(p, "outcome"), durationMs = Duration(p, "duration"), errorCode = Text(p, "errorCode"),
                }))];
            case "approval.requested":
                return [("approval.requested", Data(new
                {
                    requestId = Text(p, "requestId"), toolCallId = Text(p, "callId"), tool = Text(p, "tool"), assignees = Strings(p, "approvers"), expiresAt = Text(p, "expiresAt"),
                }))];
            case "approval.escalated":
                return [("approval.requested", Data(new { requestId = Text(p, "requestId"), assignees = Strings(p, "escalatedTo"), expiresAt = Text(p, "expiresAt"), escalated = true }))];
            case "approval.decided":
                return [("approval.decided", Data(new { requestId = Text(p, "requestId"), decision = Text(p, "decision"), decidedBy = Text(p, "decidedBy") }))];
            case "input.requested":
                return [("input.requested", Data(new { requestId = Text(p, "requestId"), question = content ? Text(p, "question") : null, expiresAt = Text(p, "expiresAt") }))];
            case "input.received":
                return [("input.received", Data(new { requestId = Text(p, "requestId"), answeredBy = Text(p, "answeredBy") }))];
            case "guardrail.verdict":
                return [("guardrail.verdict", Data(new { guardrail = Text(p, "guardrail"), stage = Text(p, "stage"), verdict = Text(p, "verdict"), reason = content ? Text(p, "reason") : null }))];
            case "delegation.started":
                return [("agent.delegated", Data(new { toolCallId = Text(p, "callId"), agent = Text(p, "childAgent"), childRunId = Text(p, "childRun") }))];
            case "delegation.completed":
                return [("agent.returned", Data(new { toolCallId = Text(p, "callId"), agent = Text(p, "childAgent"), status = Text(p, "status") }))];
            case "handoff":
                return [("agent.handoff", Data(new { from = Text(p, "from"), to = Text(p, "to") }))];
            case "events.dropped":
                return [("events.dropped", Data(new { firstDropped = Number(p, "firstDropped"), lastDropped = Number(p, "lastDropped") }))];
            case "run.failed" or "run.cancelled":
                var error = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
                return [(item.Type, Data(new
                {
                    code = error.ValueKind == JsonValueKind.Object ? Text(error, "code") : item.Type == "run.cancelled" ? "run.cancelled" : "run.failed",
                    message = error.ValueKind == JsonValueKind.Object && content ? Text(error, "message") : null,
                    retryable = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("retryable", out var r) && r.ValueKind == JsonValueKind.True,
                }))];
            case "run.completed":
                var outcome = context.Outcome is { } read ? await read(ct) : null;
                var usage = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("usage", out var u) ? u.Clone() : PlanJsonEmpty;
                var cost = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : outcome?.Cost;
                var ending = new List<(string Type, JsonElement Data)> { ("usage", Data(new { usage, cost, currency = Text(p, "currency") })) };
                if (outcome?.Citations is { } cited)
                {
                    // L07, section 5: what the run's knowledge retrieved, the citations before the message, and a warning for each statement no source
                    // supports; the answer's text without its markers.
                    ending.AddRange(cited.Retrievals.Select(r => ("retrieval.completed", Data(new { step = r.Step, origin = r.Origin, passages = r.Sources.Count, sources = r.Sources }))));
                    if (content)
                    {
                        ending.Add(("citations", cited.Citations));
                        ending.AddRange(cited.Warnings.Select(w => ("warning", Data(new { code = w.Code, message = w.Message, start = w.Start, end = w.End }))));
                    }

                    ending.Add(("message.completed", Data(new
                    {
                        text = content ? cited.Text : null,
                        structured = content ? outcome.Structured : null,
                        citations = content ? cited.Citations : (JsonElement?)null,
                    })));
                }
                else
                {
                    ending.Add(("message.completed", Data(new
                    {
                        text = content ? outcome?.Text ?? (partial.Length > 0 ? partial : null) : null,
                        structured = content ? outcome?.Structured : null,
                    })));
                }

                ending.Add(("run.completed", Data(new { runId = item.Run?.Value, reason = Text(p, "reason") })));
                return ending;
            default:
                // model.completed accumulates into usage, which run.completed carries; anything new to Studio is not shown.
                return [];
        }
    }

    private static readonly JsonElement PlanJsonEmpty = JsonElement.Parse("{}");

    private static JsonElement Data(object value) => JsonSerializer.SerializeToElement(value, Json);

    private static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    private static long? Number(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;

    private static IReadOnlyList<string> Strings(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Select(v => v.GetString()!)]
            : [];

    private static long? Duration(JsonElement payload, string name) =>
        Text(payload, name) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? (long)span.TotalMilliseconds : null;
}
