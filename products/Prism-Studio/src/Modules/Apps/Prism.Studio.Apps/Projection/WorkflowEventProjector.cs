using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Projection;

/// <summary>
/// The projection of Prism AI Workflow's events (T7.6; L07, sections 4.2 to 4.4 and 5): a pure function of the instance's events and the caller,
/// with the identifiers and the resumption rules of <see cref="AgentsEventProjector"/>, so that a client cannot tell from the stream which component
/// runs its app. The node pack's events (<c>custom.node-*</c>) become <c>node.*</c> and <c>attachment</c>; an agent's updates become content
/// attributed to their node, with an identifier where the instance stored them, so that a reconnection resumes after the last one it had; a question on <c>input:&lt;node&gt;</c> becomes <c>input.requested</c>; a gate's approval <c>approval.*</c>; an agent
/// node's run <c>agent.delegated</c>, and its end <c>agent.returned</c> with what the member spent (T7.7); a park <c>run.suspended</c> with the text so far; the end <c>usage</c>, <c>message.completed</c> and
/// <c>run.completed</c>, or <c>run.failed</c> or <c>run.cancelled</c>. For a follower (<see cref="ProjectionContext.IncludeInternal"/>) the
/// conversation variables the run set come as <c>conversation.variables</c> when it parks or ends.
/// </summary>
public sealed class WorkflowEventProjector : IEventProjector
{
    /// <summary>The event a follower gets with the conversation variables a run set.</summary>
    public const string VariablesEvent = "conversation.variables";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    // What the projection accumulates as it reads: the text of the turn, the flow's result, the usage and the conversation variables.
    private sealed class Turn
    {
        public StringBuilder Text { get; } = new();

        public StringBuilder Unstored { get; } = new();

        public string? Result { get; set; }

        public long InputTokens { get; set; }

        public long OutputTokens { get; set; }

        public decimal? Cost { get; set; }

        public Dictionary<string, JsonElement> Variables { get; } = new(StringComparer.Ordinal);

        // The agent nodes whose child runs started, by node, with each child's run: a team's members (T7.7).
        public Dictionary<string, string?> Delegated { get; } = new(StringComparer.Ordinal);

        // The citations of the answer node whose answer the user was shown, the last one's: Prism-RAG's spans and sources (T10.6; L07, section 5).
        public JsonElement? Citations { get; set; }
    }

    /// <summary>The node a Prism AI Workflow executor or port belongs to: <c>&lt;type&gt;:&lt;node&gt;</c>, <c>&lt;type&gt;:&lt;node&gt;:&lt;role&gt;</c>,
    /// <c>&lt;kind&gt;:&lt;node&gt;</c> of a port, or <c>agent.&lt;node&gt;</c> and its parts.</summary>
    public static string? NodeOf(string? executorId)
    {
        if (string.IsNullOrEmpty(executorId))
        {
            return null;
        }

        if (executorId.StartsWith("agent.", StringComparison.Ordinal))
        {
            var rest = executorId["agent.".Length..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            return slash < 0 ? rest : rest[..slash];
        }

        var parts = executorId.Split(':');
        return parts.Length >= 2 ? parts[1] : executorId;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StudioEvent> Project(IAsyncEnumerable<ComponentEvent> source, ProjectionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        var resume = AgentsEventProjector.Position.Parse(context.LastEventId);
        var passed = resume is null;
        var turn = new Turn();
        await foreach (var item in source.WithCancellation(ct))
        {
            // An agent's update that the instance did not store is content as an agent's delta is: transient, never replayed, kept for the
            // turn's text and a reconnection's snapshot. One it stored (a flow logs its agents' updates) has an identifier like any event.
            if (item.Sequence is not { } sequence)
            {
                if (item.Type == "agent.update" && Text(item.Payload, "text") is { Length: > 0 } text)
                {
                    turn.Text.Append(text);
                    turn.Unstored.Append(text);
                    if (passed && context.CanReadContent)
                    {
                        yield return new StudioEvent(string.Empty, "content.delta", Data(new { text, nodeId = NodeOf(Text(item.Payload, "executorId")) }));
                    }
                }

                continue;
            }

            var derived = Derive(item, context, turn);
            if (!passed && sequence >= resume!.Value.Sequence)
            {
                passed = true;
                if (context.CanReadContent && turn.Unstored.Length > 0 && item.Type is not ("workflow.terminated" or "workflow.waiting"))
                {
                    yield return new StudioEvent(string.Empty, "message.snapshot", Data(new { text = turn.Text.ToString() }));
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

    // The Studio events one of the instance's events gives, in order (L07, section 4.2).
    private static List<(string Type, JsonElement Data)> Derive(ComponentEvent item, ProjectionContext context, Turn turn)
    {
        var p = item.Payload;
        var properties = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object ? Pascal(props) : default;
        var content = context.CanReadContent;
        switch (item.Type)
        {
            case "workflow.started":
                return [(Flag(p, "resumed") ? "run.resumed" : "run.started", Data(new { runId = item.Run?.Value, version = Text(p, "version") }))];
            case "agent.update":
                var delta = Text(p, "text");
                turn.Text.Append(delta);
                return content && !string.IsNullOrEmpty(delta) ? [("content.delta", Data(new { text = delta, nodeId = NodeOf(Text(p, "executorId")) }))] : [];
            case "custom.node-started":
                return [("node.started", Data(new { nodeId = Text(properties, "NodeId"), step = Number(properties, "Step") }))];
            case "custom.node-completed":
                var usage = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("Usage", out var u) && u.ValueKind == JsonValueKind.Object ? u : default;
                if (usage.ValueKind == JsonValueKind.Object)
                {
                    turn.InputTokens += Number(usage, "InputTokens") ?? 0;
                    turn.OutputTokens += Number(usage, "OutputTokens") ?? 0;
                    if (usage.TryGetProperty("Cost", out var c) && c.ValueKind == JsonValueKind.Number)
                    {
                        turn.Cost = (turn.Cost ?? 0) + c.GetDecimal();
                    }
                }

                var completedNode = Text(properties, "NodeId");
                var nodeUsage = usage.ValueKind == JsonValueKind.Object ? new { inputTokens = Number(usage, "InputTokens"), outputTokens = Number(usage, "OutputTokens") } : null;
                List<(string, JsonElement)> completedEvents =
                [
                    // A node's input and output summaries for a caller who may read content, how often it was tried again, and whether a dry run
                    // gave its declared result in place of its effect (T11.1; L09, section 4).
                    ("node.completed", Data(new
                    {
                        nodeId = completedNode, port = Text(properties, "Port"), durationMs = Duration(properties, "Duration"), usage = nodeUsage,
                        retries = Number(properties, "Retries") is { } retries and > 0 ? retries : (long?)null,
                        dryRun = Flag(properties, "DryRun") ? true : (bool?)null,
                        input = content ? Summary(Text(properties, "Inputs")) : null,
                        output = content ? Summary(Text(properties, "Outputs")) : null,
                    })),
                ];

                // A member of a team that comes back: who it was, how it ended and what it spent, so a run shows who did what at what cost.
                if (completedNode is not null && turn.Delegated.Remove(completedNode, out var childRun))
                {
                    var cost = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("Cost", out var spent) && spent.ValueKind == JsonValueKind.Number ? spent.GetDecimal() : (decimal?)null;
                    completedEvents.Add(("agent.returned", Data(new { nodeId = completedNode, childRunId = childRun, status = "Completed", usage = nodeUsage, cost })));
                }

                return completedEvents;
            case "custom.node-failed":
                var failedNode = Text(properties, "NodeId");
                List<(string, JsonElement)> failedEvents =
                [
                    ("node.failed", Data(new { nodeId = failedNode, code = Text(properties, "Code"), message = content ? Text(properties, "Message") : null, handled = Flag(properties, "Handled") })),
                ];
                if (failedNode is not null && turn.Delegated.Remove(failedNode, out var failedRun))
                {
                    failedEvents.Add(("agent.returned", Data(new { nodeId = failedNode, childRunId = failedRun, status = "Failed" })));
                }

                return failedEvents;
            case "custom.node-attachment":
                return [("attachment", Data(new
                {
                    nodeId = Text(properties, "NodeId"), name = Text(properties, "Name"), mediaType = Text(properties, "MediaType"), blobKey = Text(properties, "BlobKey"),
                    sizeBytes = Number(properties, "SizeBytes"),
                }))];
            case "custom.node-citations":
                if (Text(properties, "Citations") is { } spans && Text(properties, "Sources") is { } sources)
                {
                    turn.Citations = Data(new { citations = Parse(spans), sources = Parse(sources) });
                }

                return [];
            case "custom.conversation-variable-set":
                if (Text(properties, "Key") is { } key && properties.TryGetProperty("Value", out var value))
                {
                    turn.Variables[key] = value.Clone();
                }

                return [];
            case "agent.response":
                if (Text(p, "text") is { Length: > 0 } answer && turn.Text.Length == 0)
                {
                    turn.Text.Append(answer);
                }

                return [];
            case "workflow.output":
                turn.Result = Text(p, "result");
                return [];
            case "request.pending":
                return Request(p, content, turn);
            case "request.answered" when Text(p, "portId") is { } answered && answered.StartsWith("input:", StringComparison.Ordinal):
                return [("input.received", Data(new { requestId = Text(p, "requestId"), answeredBy = Text(p, "actor") }))];
            case "approval.requested":
                return [("approval.requested", Data(new
                {
                    requestId = Text(p, "approvalId"), nodeId = NodeOf(Text(p, "executorId")), assignees = Strings(p, "assignees"), expiresAt = Text(p, "expiresAt"),
                    reason = content ? Text(p, "reason") : null,
                }))];
            case "approval.decided" when Text(p, "state") is not "Pending":
                return [("approval.decided", Data(new { requestId = Text(p, "approvalId"), decision = Decision(Text(p, "outcome"), Text(p, "state")), decidedBy = Text(p, "deciderId") }))];
            case "approval.expired":
                return [("approval.decided", Data(new { requestId = Text(p, "approvalId"), decision = "expired" }))];
            case "instance.suspended":
                return [("run.suspended", Data(new { reason = content ? Text(p, "reason") : null }))];
            case "instance.resumed":
                return [("run.resumed", Data(new { runId = item.Run?.Value, reason = content ? Text(p, "reason") : null }))];
            case "workflow.waiting":
                List<(string, JsonElement)> waiting = [("run.suspended", Data(new { reason = Text(p, "reason") }))];
                if (content && turn.Text.Length > 0)
                {
                    waiting.Add(("message.completed", Data(new { text = turn.Text.ToString() })));
                    turn.Text.Clear();
                    turn.Unstored.Clear();
                }

                AddVariables(waiting, context, turn);
                return waiting;
            case "workflow.terminated":
                return Terminated(item, p, context, turn);
            default:
                // superstep.*, executor.*, heartbeats and the rest: the overlay reads the node events.
                return [];
        }
    }

    private static List<(string Type, JsonElement Data)> Request(JsonElement p, bool content, Turn turn)
    {
        var port = Text(p, "portId") ?? string.Empty;
        var data = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("data", out var d) ? d : default;
        if (port.StartsWith("input:", StringComparison.Ordinal))
        {
            var question = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("data", out var asked) ? asked : default;
            return [("input.requested", Data(new
            {
                requestId = Text(p, "requestId"), nodeId = port["input:".Length..], question = content ? Text(question, "prompt") : null,
                schema = content && question.ValueKind == JsonValueKind.Object && question.TryGetProperty("schema", out var schema) ? schema : (JsonElement?)null,
            }))];
        }

        if (port.StartsWith("agent.", StringComparison.Ordinal) && port.EndsWith("/run", StringComparison.Ordinal))
        {
            var member = NodeOf(port);
            var child = Text(data, "run") ?? Text(data, "Run");
            if (member is not null)
            {
                turn.Delegated[member] = child;
            }

            return [("agent.delegated", Data(new { nodeId = member, childRunId = child }))];
        }

        return [];
    }

    private static List<(string Type, JsonElement Data)> Terminated(ComponentEvent item, JsonElement p, ProjectionContext context, Turn turn)
    {
        var status = Text(p, "status");
        if (status == "Completed")
        {
            var result = turn.Result is { } r ? Parse(r) : default;
            var text = result.ValueKind == JsonValueKind.Object && Text(result, "text") is { Length: > 0 } t ? t : turn.Text.Length > 0 ? turn.Text.ToString() : null;
            var structured = context.CanReadContent && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("output", out var o) ? o : (JsonElement?)null;
            List<(string, JsonElement)> completed = [("usage", Data(new { usage = new { inputTokens = turn.InputTokens, outputTokens = turn.OutputTokens }, cost = turn.Cost }))];
            if (turn.Citations is { } cited && context.CanReadContent)
            {
                // L07, section 5: the design's answer came from an answer node, whose citations Prism-RAG made; they come before the message.
                completed.Add(("citations", cited));
                completed.Add(("message.completed", Data(new { text, structured, citations = cited })));
            }
            else
            {
                completed.Add(("message.completed", Data(new { text = context.CanReadContent ? text : null, structured })));
            }

            AddVariables(completed, context, turn);
            completed.Add(("run.completed", Data(new { runId = item.Run?.Value })));
            return completed;
        }

        List<(string, JsonElement)> ended = [];
        AddVariables(ended, context, turn);
        ended.Add(status == "Cancelled"
            ? ("run.cancelled", Data(new { code = "run.cancelled", message = context.CanReadContent ? Text(p, "reason") : null }))
            : ("run.failed", Data(new { code = "run.failed", message = context.CanReadContent ? Text(p, "reason") : null, status })));
        return ended;
    }

    private static void AddVariables(List<(string, JsonElement)> events, ProjectionContext context, Turn turn)
    {
        if (context.IncludeInternal && turn.Variables.Count > 0)
        {
            events.Add((VariablesEvent, Data(new { variables = turn.Variables })));
        }
    }

    private static string Decision(string? outcome, string? state) => state switch
    {
        "Approved" => outcome == "ApproveWithModification" ? "approved_with_modification" : "approved",
        "Rejected" => "rejected",
        "Expired" => "expired",
        _ => outcome?.ToLowerInvariant() ?? "decided",
    };

    private static JsonElement Parse(string text)
    {
        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new { text });
        }
    }

    private static JsonElement Data(object value) => JsonSerializer.SerializeToElement(value, Json);

    // A summary the node pack wrote as text: its JSON where it is JSON, the text otherwise.
    private static JsonElement? Summary(string? text) => text is null ? null : Parse(text) is { ValueKind: not JsonValueKind.Undefined } parsed && text.TrimStart() is ['{' or '[', ..] ? parsed : JsonSerializer.SerializeToElement(text);

    // An event's properties with their names as the event's type writes them (Prism AI Workflow serialises them as declared), whatever casing
    // they were written in.
    private static JsonElement Pascal(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => JsonSerializer.SerializeToElement(value.EnumerateObject().ToDictionary(
            p => p.Name.Length > 0 ? char.ToUpperInvariant(p.Name[0]) + p.Name[1..] : p.Name, p => p.Name is "Value" or "value" ? p.Value : Pascal(p.Value), StringComparer.Ordinal)),
        _ => value,
    };

    private static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    private static bool Flag(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long? Number(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;

    private static IReadOnlyList<string> Strings(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
            : [];

    private static long? Duration(JsonElement payload, string name) =>
        Text(payload, name) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? (long)span.TotalMilliseconds : null;
}
