using Prism.Agents.Events;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting;

/// <summary>A run's lifecycle event, as a handler receives it (design 08, section 3.6; STA-8). Delivered at least once, in order for a run; a
/// repeat carries the same <see cref="DeliveryId"/>, which is how a handler recognises it.</summary>
/// <param name="DeliveryId">The stable identifier of the delivery: <c>&lt;run id&gt;:&lt;sequence&gt;</c>, the event's own.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Event">The run event it comes from.</param>
public sealed record RunLifecycleEvent(string DeliveryId, RunLifecycleKind Kind, TenantId Tenant, RunId Run, RunEvent Event)
{
    /// <summary>Whether the deliverer knows that it delivered this event before, such as after a handler failed; a delivery repeated after a
    /// process stopped may not know it, and carries the same <see cref="DeliveryId"/>.</summary>
    public bool Redelivered { get; init; }

    /// <summary>The lifecycle kind of a run event, or null for an event that is not one.</summary>
    /// <param name="runEvent">The event.</param>
    /// <returns>The kind, or null.</returns>
    public static RunLifecycleKind? KindOf(RunEvent runEvent) => runEvent switch
    {
        RunStartedEvent => RunLifecycleKind.Started,
        RunSuspendedEvent => RunLifecycleKind.Suspended,
        RunResumedEvent => RunLifecycleKind.Resumed,
        RunEndedEvent { Status: Runs.RunStatus.Completed } => RunLifecycleKind.Completed,
        RunEndedEvent { Status: Runs.RunStatus.Cancelled } => RunLifecycleKind.Cancelled,
        RunEndedEvent => RunLifecycleKind.Failed,
        ApprovalRequestedEvent => RunLifecycleKind.ApprovalRequested,
        ApprovalDecidedEvent => RunLifecycleKind.ApprovalDecided,
        _ => null,
    };
}
