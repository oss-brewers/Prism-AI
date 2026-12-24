using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow;

/// <summary>What the turn lends the engine for one advance (design 08, sections 1 and 3.6): the process that holds the run, the operator's
/// request to stop after the step, the answers of the step that waited, and the run's events, which Prism AI Workflow stores before it delivers
/// them. A text delta goes out as a transient <c>llm.delta</c>, a model call's completion as <c>llm.completed</c>, and every other event as
/// <c>custom.&lt;type&gt;</c>; each carries the event itself, from which <see cref="PrismWorkflowEventMapper"/> reads it back.</summary>
internal sealed class WorkflowRunSegment(string hostInstance, Func<bool> stopRequested, IReadOnlyList<RequestAnswer> answers, INodeNotifier notifier, string executorId)
    : IRunSegment
{
    public string HostInstance { get; } = hostInstance;

    public bool StopRequested => stopRequested();

    public IReadOnlyList<RequestAnswer> Answers { get; } = answers;

    public async ValueTask EmitAsync(RunEvent runEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        var json = RunEventJson.Serialize(runEvent with { Sequence = 0 });
        switch (runEvent)
        {
            case ContentDeltaEvent or ReasoningDeltaEvent:
                await notifier.EmitReservedAsync(WorkflowEventTypes.LlmDelta, new DeltaPayload(executorId, runEvent is ContentDeltaEvent c ? c.Text : ((ReasoningDeltaEvent)runEvent).Text, json),
                    transient: true, ct);
                break;
            case ModelCompletedEvent model:
                await notifier.EmitReservedAsync(WorkflowEventTypes.LlmCompleted, new CompletedPayload(executorId, model.Model, model.Usage.InputTokens, model.Usage.OutputTokens,
                    model.Usage.Cost, (long)model.Latency.TotalMilliseconds, model.FinishReason, json), transient: false, ct);
                break;
            default:
                if (runEvent.IsTransient)
                {
                    // A transient event of another kind is not one a run host delivers on this path.
                    return;
                }

                await notifier.NotifyAsync(runEvent.Type, json, ct);
                break;
        }
    }

    /// <summary>The payload of <c>llm.delta</c>: Prism AI Workflow's shape, with the run event.</summary>
    internal sealed record DeltaPayload(string ExecutorId, string Delta, JsonElement RunEvent);

    /// <summary>The payload of <c>llm.completed</c>: Prism AI Workflow's published shape, with the run event.</summary>
    internal sealed record CompletedPayload(string ExecutorId, string? Model, long? InputTokens, long? OutputTokens, decimal? CostUsd, long LatencyMs, string? FinishReason,
        JsonElement RunEvent);
}
