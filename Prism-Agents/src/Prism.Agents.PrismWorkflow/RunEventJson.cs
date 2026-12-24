using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Agents.Events;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The stored form of a run event in Prism AI Workflow's event store (design 08, section 3.6): the event's own JSON, whose
/// <c>type</c> names its record. An event the reader does not know is skipped, so that a newer writer's event does not stop an older reader.</summary>
internal static class RunEventJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static readonly Dictionary<string, Type> Types = new(StringComparer.Ordinal)
    {
        ["run.started"] = typeof(RunStartedEvent),
        ["run.resumed"] = typeof(RunResumedEvent),
        ["run.suspended"] = typeof(RunSuspendedEvent),
        ["run.completed"] = typeof(RunEndedEvent),
        ["run.failed"] = typeof(RunEndedEvent),
        ["run.cancelled"] = typeof(RunEndedEvent),
        ["step.started"] = typeof(StepStartedEvent),
        ["step.completed"] = typeof(StepCompletedEvent),
        ["model.completed"] = typeof(ModelCompletedEvent),
        ["tool.started"] = typeof(ToolStartedEvent),
        ["tool.completed"] = typeof(ToolCompletedEvent),
        ["approval.requested"] = typeof(ApprovalRequestedEvent),
        ["approval.decided"] = typeof(ApprovalDecidedEvent),
        ["approval.escalated"] = typeof(ApprovalEscalatedEvent),
        ["input.requested"] = typeof(InputRequestedEvent),
        ["input.received"] = typeof(InputReceivedEvent),
        ["guardrail.verdict"] = typeof(GuardrailVerdictEvent),
        ["content.delta"] = typeof(ContentDeltaEvent),
        ["reasoning.delta"] = typeof(ReasoningDeltaEvent),
        ["events.dropped"] = typeof(EventsDroppedEvent),
    };

    public static JsonElement Serialize(RunEvent runEvent)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        return JsonSerializer.SerializeToElement(runEvent, runEvent.GetType(), Options);
    }

    public static RunEvent? Deserialize(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
            || !Types.TryGetValue(type.GetString()!, out var target))
        {
            return null;
        }

        try
        {
            return (RunEvent?)json.Deserialize(target, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsKnown(string type) => Types.ContainsKey(type);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
