using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

namespace PrismRag.Abstractions.Agents;

/// <summary>A framework event as a host stores it: its kind, the executor it concerns, and its payload.</summary>
/// <param name="Kind">One of <see cref="HostEventKinds"/>.</param>
/// <param name="ExecutorId">The executor, for the events of one.</param>
/// <param name="Payload">The event's data as JSON; an empty object when it has none.</param>
public sealed record HostEventData(string Kind, string? ExecutorId, JsonElement Payload);

/// <summary>
/// How a framework event becomes a host event (design document 04, section 6.7), the same for every host. A host decides
/// itself what to do with <see cref="WorkflowStartedEvent"/> on a resume and with <see cref="RequestInfoEvent"/>; this
/// maps the rest. A custom event keeps its type name and every public property, not only its data, so that the node
/// events of a canvas keep their step, port, duration and failure code.
/// </summary>
public static class HostEventMapping
{
    private static readonly JsonElement _empty = JsonSerializer.SerializeToElement(new { });

    /// <summary>The payload of an event without data.</summary>
    public static JsonElement Empty => _empty;

    /// <summary>Maps a framework event to the kind, executor and payload a host stores.</summary>
    public static HostEventData Map(WorkflowEvent workflowEvent)
    {
        ArgumentNullException.ThrowIfNull(workflowEvent);
        return workflowEvent switch
        {
            WorkflowStartedEvent => new(HostEventKinds.RunStarted, null, Payload(workflowEvent.Data)),
            SuperStepStartedEvent => new(HostEventKinds.SuperstepStarted, null, _empty),
            SuperStepCompletedEvent => new(HostEventKinds.SuperstepCompleted, null, _empty),
            ExecutorInvokedEvent invoked => new(HostEventKinds.ExecutorInvoked, invoked.ExecutorId, _empty),
            ExecutorCompletedEvent completed => new(HostEventKinds.ExecutorCompleted, completed.ExecutorId, _empty),
            ExecutorFailedEvent failed => new(HostEventKinds.ExecutorFailed, failed.ExecutorId, Payload(failed.Data)),
            WorkflowErrorEvent error => new(HostEventKinds.RunFailed, null, Payload(error.Data)),
            AgentResponseUpdateEvent update => new(HostEventKinds.AgentUpdate, update.ExecutorId, Payload(update.Data)),
            WorkflowOutputEvent output => new(HostEventKinds.RunOutput, null, Payload(output.Data)),
            RequestInfoEvent request => new(HostEventKinds.Request, null, RequestPayload(request.Request)),
            _ => new(HostEventKinds.Custom, (workflowEvent as ExecutorEvent)?.ExecutorId, JsonSerializer.SerializeToElement(new { type = workflowEvent.GetType().FullName, data = Whole(workflowEvent) })),
        };
    }

    /// <summary>The payload of a request event: its id, its port and its data.</summary>
    public static JsonElement RequestPayload(ExternalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return JsonSerializer.SerializeToElement(new { requestId = request.RequestId, portId = request.PortInfo.PortId, data = RequestData(request) });
    }

    /// <summary>The data of a request as JSON.</summary>
    public static JsonElement RequestData(ExternalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.TryGetDataAs<JsonElement>(out var value) ? value.Clone() : Payload(request.Data);
    }

    /// <summary>An event's data as JSON; what cannot be written as JSON is kept as its text.</summary>
    public static JsonElement Payload(object? data)
    {
        if (data is null)
        {
            return _empty;
        }

        if (data is Exception exception)
        {
            // The kind and the message of a failure; never its stack, which is for the logs.
            return JsonSerializer.SerializeToElement(new { type = exception.GetType().Name, message = exception.Message });
        }

        object value = data is PortableValue portable
            ? portable.Is<JsonElement>(out var portableElement) ? portableElement : portable.As<object>() ?? string.Empty
            : data;
        return value is JsonElement element ? element.Clone() : Serialize(value);
    }

    // Every public property of a custom event; its data alone when the event cannot be written whole.
    private static JsonElement Whole(WorkflowEvent workflowEvent)
    {
        try
        {
            return JsonSerializer.SerializeToElement(workflowEvent, workflowEvent.GetType());
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or JsonException)
        {
            return Payload(workflowEvent.Data);
        }
    }

    private static JsonElement Serialize(object value)
    {
        try
        {
            return JsonSerializer.SerializeToElement(value, value.GetType());
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or JsonException)
        {
            return JsonSerializer.SerializeToElement(value.ToString());
        }
    }
}
