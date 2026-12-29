using System.Text.Json;

namespace Prism.Studio.Planes;

/// <summary>Prism AI Workflow, as Studio reaches it (L01, section 7; L06, section 3.3). Every call is under the workspace as tenant.</summary>
public interface IRunPlane : IPlane
{
    /// <summary>Starts an instance of a published flow; the run identifier is its idempotency key.</summary>
    ValueTask<FlowRunStarted> StartAsync(Principal by, FlowRunStart start, CancellationToken ct);

    /// <summary>An instance; null when the workspace has no such instance.</summary>
    ValueTask<FlowRunInfo?> GetAsync(Principal by, string instanceId, CancellationToken ct);

    /// <summary>An instance's events after a sequence, uninterpreted.</summary>
    IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, string instanceId, long afterSequence, bool follow, CancellationToken ct);

    /// <summary>An instance's pending requests and approvals.</summary>
    ValueTask<IReadOnlyList<PendingItem>> GetRequestsAsync(Principal by, string instanceId, CancellationToken ct);

    /// <summary>Answers a request of an instance.</summary>
    ValueTask RespondAsync(Principal by, string instanceId, string requestId, JsonElement response, CancellationToken ct);

    /// <summary>The workspace's pending approval steps.</summary>
    ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct);

    /// <summary>The workspace's open questions of flows' nodes, across its instances (T11.2); none where the component cannot list them.</summary>
    ValueTask<IReadOnlyList<PendingItem>> ListRequestsAsync(Principal by, ApprovalQuery query, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<PendingItem>>([]);

    /// <summary>Decides an approval step.</summary>
    ValueTask DecideAsync(Principal by, string approvalId, ApprovalDecision decision, CancellationToken ct);

    /// <summary>Cancels an instance.</summary>
    ValueTask CancelAsync(Principal by, string instanceId, string? reason, CancellationToken ct);

    /// <summary>Suspends an instance.</summary>
    ValueTask SuspendAsync(Principal by, string instanceId, string? reason, CancellationToken ct);

    /// <summary>Resumes a suspended instance.</summary>
    ValueTask ResumeAsync(Principal by, string instanceId, string? reason, CancellationToken ct);

    /// <summary>Runs an instance again: anew, or from its last checkpoint.</summary>
    ValueTask<FlowRunStarted> RerunAsync(Principal by, string instanceId, bool fromLastCheckpoint, CancellationToken ct);

    /// <summary>Publishes a domain event that waiting instances can receive.</summary>
    ValueTask PublishEventAsync(Principal by, string topic, string? correlationKey, JsonElement payload, CancellationToken ct);

    /// <summary>Erases an instance.</summary>
    ValueTask<ErasureReport> EraseInstanceAsync(Principal by, string instanceId, CancellationToken ct);

    /// <summary>Erases every instance of the workspace.</summary>
    ValueTask<ErasureReport> EraseTenantAsync(Principal by, CancellationToken ct);
}

/// <summary>An instance to start.</summary>
/// <param name="Workflow">The workflow artefact's name.</param>
/// <param name="Version">Its version.</param>
/// <param name="Run">The run identifier, which is the instance's idempotency key.</param>
public sealed record FlowRunStart(string Workflow, string Version, RunId Run)
{
    /// <summary>The start context: the run's input.</summary>
    public JsonElement? Context { get; init; }

    /// <summary>A correlation identifier.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Who started it.</summary>
    public string? Initiator { get; init; }

    /// <summary>The most time it may live.</summary>
    public TimeSpan? MaxLifetime { get; init; }

    /// <summary>An interactive start, claimed by the instance that accepted it.</summary>
    public bool Interactive { get; init; }
}

/// <summary>A started instance.</summary>
public sealed record FlowRunStarted(string InstanceId, bool Duplicate);

/// <summary>An instance's state.</summary>
/// <param name="InstanceId">The instance.</param>
/// <param name="Workflow">The workflow's name.</param>
/// <param name="Version">The workflow's version.</param>
/// <param name="Status">Prism AI Workflow's status: <c>Pending</c>, <c>Running</c>, <c>AwaitingInput</c>, <c>AwaitingApproval</c>, <c>Suspended</c>, <c>Completed</c>, <c>Failed</c>, <c>DeadStopped</c>, <c>Cancelled</c>, …</param>
public sealed record FlowRunInfo(string InstanceId, string Workflow, string Version, string Status)
{
    /// <summary>The result, once completed.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>Why it ended.</summary>
    public string? TerminalReason { get; init; }

    /// <summary>When it was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>The start context it was given: the run's input, which a rerun gives again (T11.1).</summary>
    public JsonElement? Context { get; init; }
}

/// <summary>A domain event of a workspace, as the run plane hands it to a subscriber (T9.4; L07, section 7.3).</summary>
/// <param name="Id">The event's stable identifier: a redelivery carries the same one.</param>
/// <param name="Topic">Its topic, such as <c>orders.placed</c>.</param>
/// <param name="Payload">Its payload.</param>
public sealed record FlowDomainEvent(string Id, string Topic, JsonElement Payload)
{
    /// <summary>The correlation key it was published with.</summary>
    public string? CorrelationKey { get; init; }

    /// <summary>When it happened.</summary>
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>Subscriptions to the domain events of a workspace through the run plane (T9.4; L07, section 7.3), for an app of a flow that starts on an
/// event. A run plane that can deliver events implements it beside <see cref="IRunPlane"/>. When Prism AI Workflow accepts triggers on definitions
/// from a source (STU-DEP-2), the subscription moves into the flow plan.</summary>
public interface IRunEventSubscriptions
{
    /// <summary>Subscribes to the events of the principal's workspace whose topic matches <paramref name="topicFilter"/>. Subscribers that share a
    /// <paramref name="group"/> compete, so that one of them takes each event where the transport allows it; a delivery may still come twice, which
    /// the subscriber makes harmless by the event's identifier. Disposing the handle ends the subscription. A handler that throws asks for the
    /// event again.</summary>
    ValueTask<IAsyncDisposable> SubscribeEventsAsync(Principal by, string topicFilter, string group, Func<FlowDomainEvent, CancellationToken, ValueTask> handler,
        CancellationToken ct);
}
