using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Runs;

/// <summary>
/// Turns the events a host stores into the public run events (design document 04, section 7). Framework events are
/// internal: supersteps, executor invocations and outputs become nothing here; outputs are given with
/// <see cref="RunEventTypes.RunCompleted"/> once the run rests completed. Agent updates and attachments are projected
/// from Phase 6 on; the pipeline subset is projected now.
/// </summary>
public static class RunEventProjector
{
    private static readonly string _nodeStarted = typeof(NodeStartedEvent).FullName!;
    private static readonly string _nodeCompleted = typeof(NodeCompletedEvent).FullName!;
    private static readonly string _nodeFailed = typeof(NodeFailedEvent).FullName!;

    /// <summary>The port id prefix of a tool approval, whose request is an approval rather than an input.</summary>
    public const string ApprovalPortPrefix = "approval:";

    /// <summary>The public events of one host event: none, or one.</summary>
    public static IEnumerable<RunEvent> Project(HostEvent hostEvent)
    {
        ArgumentNullException.ThrowIfNull(hostEvent);
        if (ProjectOne(hostEvent) is { } projected)
        {
            yield return projected;
        }
    }

    /// <summary>The problem details of a failed run, from the event that failed it.</summary>
    public static JsonElement Problem(string? code, string? message) =>
        JsonSerializer.SerializeToElement(new { title = "The run failed.", detail = message ?? "The run failed.", code = code ?? "run.failed" });

    private static RunEvent? ProjectOne(HostEvent hostEvent)
    {
        RunEvent Event(string type, string? nodeId, object data) =>
            new(hostEvent.Run, hostEvent.Sequence, hostEvent.At, type, nodeId, data as JsonElement? ?? JsonSerializer.SerializeToElement(data));

        var payload = hostEvent.Payload;
        switch (hostEvent.Kind)
        {
            case HostEventKinds.RunStarted:
                return Event(RunEventTypes.RunStarted, null, payload);
            case HostEventKinds.RunSuspended:
                return Event(RunEventTypes.RunSuspended, null, new { reason = "awaiting_input" });
            case HostEventKinds.RunResumed:
                return Event(RunEventTypes.RunResumed, null, HostEventMapping.Empty);
            case HostEventKinds.RunCancelled:
                return Event(RunEventTypes.RunCancelled, null, new { title = "The run was cancelled." });
            case HostEventKinds.RunExpired:
                return Event(RunEventTypes.RunExpired, null, new { title = "The run waited longer than it may." });
            case HostEventKinds.RunFailed:
                return Event(RunEventTypes.RunFailed, null, Problem(Text(payload, "code"), Text(payload, "message")));
            case HostEventKinds.Request:
                var portId = Text(payload, "portId") ?? string.Empty;
                var approval = portId.StartsWith(ApprovalPortPrefix, StringComparison.Ordinal);
                var separator = portId.IndexOf(':', StringComparison.Ordinal);
                return Event(
                    approval ? RunEventTypes.ApprovalRequested : RunEventTypes.InputRequested,
                    separator < 0 ? null : portId[(separator + 1)..],
                    new { requestId = Text(payload, "requestId"), portId, data = payload.TryGetProperty("data", out var data) ? data : HostEventMapping.Empty });
            case HostEventKinds.Custom:
                return Node(hostEvent, payload, Event);
            default:
                return null;
        }
    }

    private static RunEvent? Node(HostEvent hostEvent, JsonElement payload, Func<string, string?, object, RunEvent> make)
    {
        var type = Text(payload, "type");
        if (!payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var nodeId = Text(data, nameof(NodeStartedEvent.NodeId));
        if (type == _nodeStarted)
        {
            return make(RunEventTypes.NodeStarted, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, step = data.TryGetProperty(nameof(NodeStartedEvent.Step), out var step) ? step.GetInt32() : 0 });
        }

        if (type == _nodeCompleted)
        {
            return make(RunEventTypes.NodeCompleted, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, port = Text(data, nameof(NodeCompletedEvent.Port)), durationMs = Milliseconds(data) });
        }

        if (type == _nodeFailed)
        {
            return make(RunEventTypes.NodeFailed, nodeId, new { nodeId, executorId = hostEvent.ExecutorId, code = Text(data, nameof(NodeFailedEvent.Code)), message = Text(data, nameof(NodeFailedEvent.Message)), durationMs = Milliseconds(data) });
        }

        return null;
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Milliseconds(JsonElement data) =>
        Text(data, nameof(NodeCompletedEvent.Duration)) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var duration)
            ? (long)duration.TotalMilliseconds
            : 0;
}
