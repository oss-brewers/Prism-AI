using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Sees every event this process stores for Prism AI Workflow (design 08, section 3.6), and wakes the projection of the run whose
/// instance stored it. The event is stored and delivered first, as it would be without the observer; the observer only asks.</summary>
internal sealed class RunEventObserver(INotificationSink inner, RunProjectionQueue projections) : INotificationSink
{
    public async ValueTask PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        await inner.PublishAsync(envelope, cancellationToken);
        if (!envelope.IsStreamOnly && (envelope.WorkflowName is null || AgentRunWorkflow.AgentOf(envelope.WorkflowName) is not null))
        {
            projections.Request(envelope.InstanceId);
        }
    }
}
