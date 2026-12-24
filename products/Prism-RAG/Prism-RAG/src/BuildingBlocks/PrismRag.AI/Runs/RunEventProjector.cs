using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Runs;

/// <summary>
/// Turns the events a host stores into the public run events (design document 04, section 7). Framework events are
/// internal: supersteps, executor invocations and outputs become nothing here; outputs are given with
/// <see cref="RunEventTypes.RunCompleted"/> once the run rests completed. An agent's update becomes one public event per
/// content it carries (text, reasoning, a tool call, a tool's result), each with the host event's sequence, so that a
/// client resuming after that sequence has had them all. A stored event of an older or newer form is read for what it
/// has: a property it lacks takes its default, and one it has besides is ignored.
/// </summary>
public static class RunEventProjector
{
    private static readonly string _nodeStarted = typeof(NodeStartedEvent).FullName!;
    private static readonly string _nodeCompleted = typeof(NodeCompletedEvent).FullName!;
    private static readonly string _nodeFailed = typeof(NodeFailedEvent).FullName!;
    private static readonly string _attachment = typeof(NodeAttachmentEvent).FullName!;

    /// <summary>The port id prefix of a tool approval, whose request is an approval rather than an input.</summary>
    public const string ApprovalPortPrefix = NodeRequestKinds.Approval + ":";

    /// <summary>The public events of one host event: none, one, or one per content of an agent's update.</summary>
    public static IEnumerable<RunEvent> Project(HostEvent hostEvent)
    {
        ArgumentNullException.ThrowIfNull(hostEvent);
        return hostEvent.Kind == HostEventKinds.AgentUpdate ? AgentUpdate(hostEvent) : ProjectOne(hostEvent) is { } projected ? [projected] : [];
    }

    /// <summary>The problem details of a failed run, from the event that failed it.</summary>
    public static JsonElement Problem(string? code, string? message) =>
        JsonSerializer.SerializeToElement(new { title = "The run failed.", detail = message ?? "The run failed.", code = code ?? "run.failed" });

    private static RunEvent Event(HostEvent hostEvent, string type, string? nodeId, object data) =>
        new(hostEvent.Run, hostEvent.Sequence, hostEvent.At, type, nodeId, data as JsonElement? ?? JsonSerializer.SerializeToElement(data));

    private static RunEvent? ProjectOne(HostEvent hostEvent)
    {
        var payload = hostEvent.Payload;
        switch (hostEvent.Kind)
        {
            case HostEventKinds.RunStarted:
                return Event(hostEvent, RunEventTypes.RunStarted, null, payload);
            case HostEventKinds.RunSuspended:
                return Event(hostEvent, RunEventTypes.RunSuspended, null, new { reason = "awaiting_input" });
            case HostEventKinds.RunResumed:
                return Event(hostEvent, RunEventTypes.RunResumed, null, HostEventMapping.Empty);
            case HostEventKinds.RunCancelled:
                return Event(hostEvent, RunEventTypes.RunCancelled, null, new { title = "The run was cancelled." });
            case HostEventKinds.RunExpired:
                return Event(hostEvent, RunEventTypes.RunExpired, null, new { title = "The run waited longer than it may." });
            case HostEventKinds.RunFailed:
                return Event(hostEvent, RunEventTypes.RunFailed, null, Problem(Text(payload, "code"), Text(payload, "message")));
            case HostEventKinds.Request:
                var portId = Text(payload, "portId") ?? string.Empty;
                var approval = portId.StartsWith(ApprovalPortPrefix, StringComparison.Ordinal);
                var separator = portId.IndexOf(':', StringComparison.Ordinal);
                return Event(
                    hostEvent,
                    approval ? RunEventTypes.ApprovalRequested : RunEventTypes.InputRequested,
                    separator < 0 ? null : portId[(separator + 1)..],
                    new { requestId = Text(payload, "requestId"), portId, data = payload.TryGetProperty("data", out var data) ? data : HostEventMapping.Empty });
            case HostEventKinds.Custom:
                return Custom(hostEvent, payload);
            default:
                return null;
        }
    }

    private static RunEvent? Custom(HostEvent hostEvent, JsonElement payload)
    {
        var type = Text(payload, "type");
        if (!payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var nodeId = Text(data, nameof(NodeStartedEvent.NodeId));
        if (type == _nodeStarted)
        {
            return Event(hostEvent, RunEventTypes.NodeStarted, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, step = data.TryGetProperty(nameof(NodeStartedEvent.Step), out var step) ? step.GetInt32() : 0 });
        }

        if (type == _nodeCompleted)
        {
            var usage = data.TryGetProperty(nameof(NodeCompletedEvent.Usage), out var used) && used.ValueKind == JsonValueKind.Object
                ? new { inputTokens = Number(used, nameof(NodeUsage.InputTokens)), outputTokens = Number(used, nameof(NodeUsage.OutputTokens)) }
                : null;
            return usage is null
                ? Event(hostEvent, RunEventTypes.NodeCompleted, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, port = Text(data, nameof(NodeCompletedEvent.Port)), durationMs = Milliseconds(data) })
                : Event(hostEvent, RunEventTypes.NodeCompleted, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, port = Text(data, nameof(NodeCompletedEvent.Port)), durationMs = Milliseconds(data), usage });
        }

        if (type == _nodeFailed)
        {
            var handled = data.TryGetProperty(nameof(NodeFailedEvent.Handled), out var flag) && flag.ValueKind == JsonValueKind.True;
            return Event(hostEvent, RunEventTypes.NodeFailed, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, code = Text(data, nameof(NodeFailedEvent.Code)), message = Text(data, nameof(NodeFailedEvent.Message)), durationMs = Milliseconds(data), handled });
        }

        if (type == _attachment)
        {
            return Event(hostEvent, RunEventTypes.Attachment, nodeId, new
            {
                nodeId,
                name = Text(data, nameof(NodeAttachmentEvent.Name)),
                mediaType = Text(data, nameof(NodeAttachmentEvent.MediaType)),
                blobKey = Text(data, nameof(NodeAttachmentEvent.BlobKey)),
                sizeBytes = Number(data, nameof(NodeAttachmentEvent.SizeBytes)),
            });
        }

        return null;
    }

    // The contents of an agent's update, as the framework writes them: "$type" text, reasoning, functionCall or functionResult.
    private static IEnumerable<RunEvent> AgentUpdate(HostEvent hostEvent)
    {
        var nodeId = NodeOf(hostEvent.ExecutorId);
        if (Property(hostEvent.Payload, "Contents") is not { ValueKind: JsonValueKind.Array } contents)
        {
            yield break;
        }

        foreach (var content in contents.EnumerateArray())
        {
            switch (Text(content, "$type"))
            {
                case "text" when Text(content, "Text") is { Length: > 0 } text:
                    yield return Event(hostEvent, RunEventTypes.ContentDelta, nodeId, new { nodeId, text });
                    break;
                case "reasoning" when Text(content, "Text") is { Length: > 0 } reasoning:
                    yield return Event(hostEvent, RunEventTypes.ReasoningDelta, nodeId, new { nodeId, text = reasoning });
                    break;
                case "functionCall":
                    yield return Event(hostEvent, RunEventTypes.ToolStarted, nodeId, new
                    {
                        nodeId,
                        callId = Text(content, "CallId"),
                        name = Text(content, "Name"),
                        arguments = Property(content, "Arguments") ?? HostEventMapping.Empty,
                    });
                    break;
                case "functionResult":
                    yield return Event(hostEvent, RunEventTypes.ToolCompleted, nodeId, new
                    {
                        nodeId,
                        callId = Text(content, "CallId"),
                        result = Property(content, "Result") ?? JsonSerializer.SerializeToElement<object?>(null),
                    });
                    break;
            }
        }
    }

    // The node of an executor id, <type>:<nodeId>.
    private static string? NodeOf(string? executorId)
    {
        var separator = executorId?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return separator < 0 ? executorId : executorId![(separator + 1)..];
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? Text(JsonElement element, string property) =>
        Property(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long Number(JsonElement element, string property) =>
        Property(element, property) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : 0;

    private static long Milliseconds(JsonElement data) =>
        Text(data, nameof(NodeCompletedEvent.Duration)) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var duration)
            ? (long)duration.TotalMilliseconds
            : 0;
}
