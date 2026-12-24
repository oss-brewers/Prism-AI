using System.Text.Json;
using Prism.Workflows.Abstractions;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;

/// <summary>
/// Prism Workflow's stored events as host events (design document 04, section 6.7), one for one and with the same sequence,
/// so that the host's sequence is Prism Workflow's and stays gap-free. An envelope it has no kind for becomes <c>custom</c>
/// with its type kept, never nothing.
/// </summary>
public static class PrismWorkflowEventMapper
{
    /// <summary>The Prism Workflow event types after which a run that rests has said all it will: a park, an end, a cancel.</summary>
    public static IReadOnlySet<string> RestingTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        WorkflowEventTypes.WorkflowWaiting, WorkflowEventTypes.WorkflowTerminated, WorkflowEventTypes.InstanceCancelled, WorkflowEventTypes.ApprovalExpired,
    };

    /// <summary>The host event of a stored Prism Workflow event of the run.</summary>
    public static HostEvent Map(RunId run, EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var (kind, payload) = KindOf(envelope);
        return new HostEvent(run, envelope.Sequence, envelope.OccurredAt, kind, envelope.ExecutorId, payload);
    }

    private static (string Kind, JsonElement Payload) KindOf(EventEnvelope envelope)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
        var payload = document.RootElement;
        switch (envelope.EventType)
        {
            case WorkflowEventTypes.WorkflowStarted:
                return (Flag(payload, "resumed") ? HostEventKinds.RunResumed : HostEventKinds.RunStarted, HostEventMapping.Empty);
            case WorkflowEventTypes.SuperstepStarted:
                return (HostEventKinds.SuperstepStarted, HostEventMapping.Empty);
            case WorkflowEventTypes.SuperstepCompleted:
                return (HostEventKinds.SuperstepCompleted, HostEventMapping.Empty);
            case WorkflowEventTypes.ExecutorInvoked:
                return (HostEventKinds.ExecutorInvoked, HostEventMapping.Empty);
            case WorkflowEventTypes.ExecutorCompleted:
                return (HostEventKinds.ExecutorCompleted, HostEventMapping.Empty);
            case WorkflowEventTypes.ExecutorFailed:
                return (HostEventKinds.ExecutorFailed, JsonSerializer.SerializeToElement(new { type = Text(payload, "exceptionType"), message = Text(payload, "message") }));
            case WorkflowEventTypes.AgentUpdate:
                return (HostEventKinds.AgentUpdate, JsonSerializer.SerializeToElement(new
                {
                    contents = payload.TryGetProperty("contents", out var contents) && contents.ValueKind == JsonValueKind.Array ? contents.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>()),
                    text = Text(payload, "text"),
                    role = Text(payload, "role"),
                    messageId = Text(payload, "messageId"),
                }));

            // As the framework means it, and as the built-in host stores it: an agent's response is an output of the run.
            case WorkflowEventTypes.AgentResponse:
                return (HostEventKinds.RunOutput, payload.Clone());
            case WorkflowEventTypes.WorkflowOutput:
                return (HostEventKinds.RunOutput, Output(payload));
            case WorkflowEventTypes.RequestPending:
                return (HostEventKinds.Request, JsonSerializer.SerializeToElement(new
                {
                    requestId = Text(payload, "requestId"),
                    portId = Text(payload, "portId"),
                    data = payload.TryGetProperty("data", out var data) && data.ValueKind != JsonValueKind.Null ? data.Clone() : HostEventMapping.Empty,
                }));
            case WorkflowEventTypes.WorkflowWaiting:
                return (HostEventKinds.RunSuspended, HostEventMapping.Empty);
            case WorkflowEventTypes.InstanceCancelled:
                return (Flag(payload, "expired") ? HostEventKinds.RunExpired : HostEventKinds.RunCancelled, HostEventMapping.Empty);
            case WorkflowEventTypes.WorkflowTerminated:
                switch (Text(payload, "status"))
                {
                    case nameof(InstanceStatus.Failed) or nameof(InstanceStatus.DeadStopped):
                        return (HostEventKinds.RunFailed, JsonSerializer.SerializeToElement(new { code = (string?)null, message = Text(payload, "reason") }));
                    case nameof(InstanceStatus.Cancelled):
                        return (HostEventKinds.RunCancelled, HostEventMapping.Empty);
                    default:
                        return Custom(envelope.EventType, payload);
                }

            default:
                if (envelope.EventType.StartsWith("custom.", StringComparison.Ordinal) && Text(payload, "eventType") is { } type)
                {
                    // An executor's own event: its type, and every public property it has, as the built-in host keeps them.
                    var whole = payload.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
                        ? properties
                        : payload.TryGetProperty("data", out var only) ? only : HostEventMapping.Empty;
                    return (HostEventKinds.Custom, JsonSerializer.SerializeToElement(new { type, data = whole.Clone() }));
                }

                return Custom(envelope.EventType, payload);
        }
    }

    private static (string, JsonElement) Custom(string type, JsonElement payload) =>
        (HostEventKinds.Custom, JsonSerializer.SerializeToElement(new { type, data = payload.Clone() }));

    // Prism Workflow stores an output as its JSON text; the host stores the output itself.
    private static JsonElement Output(JsonElement payload)
    {
        if (Text(payload, "result") is not { } result)
        {
            return HostEventMapping.Empty;
        }

        try
        {
            using var output = JsonDocument.Parse(result);
            return output.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(result);
        }
    }

    private static bool Flag(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
