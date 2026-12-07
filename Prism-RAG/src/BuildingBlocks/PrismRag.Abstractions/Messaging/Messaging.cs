using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Messaging;

/// <summary>What a job queue can do itself.</summary>
[Flags]
public enum QueueCapabilities
{
    /// <summary>Nothing beyond the basics.</summary>
    None = 0,

    /// <summary>Jobs with a higher priority are leased first.</summary>
    Priorities = 1 << 0,

    /// <summary>A job can be made invisible until a later time.</summary>
    DelayedDelivery = 1 << 1,

    /// <summary>The queue tells a waiting worker that work has arrived, so the worker need not poll.</summary>
    PushSignals = 1 << 2,

    /// <summary>A second job with the same deduplication key is dropped.</summary>
    Deduplication = 1 << 3,

    /// <summary>Leasing shares capacity fairly between fair-share keys.</summary>
    FairShare = 1 << 4,

    /// <summary><see cref="IJobQueue.ReleaseAsync"/> gives a job back without counting the lease as an attempt.</summary>
    UncountedRelease = 1 << 5,
}

/// <summary>
/// What travels through a queue: the id of a job and what is needed to route it. The job record itself, with
/// its status, attempts and result, stays in the relational store whatever the queue is.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record JobEnvelope
{
    /// <summary>The id of the job record.</summary>
    public required string JobId { get; init; }

    /// <summary>The queue the job is in.</summary>
    public required string Queue { get; init; }

    /// <summary>The kind of job, which selects the handler.</summary>
    public required string JobType { get; init; }

    /// <summary>The workspace the job belongs to, when it belongs to one.</summary>
    public WorkspaceId? Workspace { get; init; }

    /// <summary>The key capacity is shared fairly by, normally the workspace.</summary>
    public string? FairShareKey { get; init; }

    /// <summary>Further routing values. Never the payload of the job.</summary>
    public IReadOnlyDictionary<string, string> Routing { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>How a job is enqueued.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record EnqueueOptions
{
    /// <summary>How long the job stays invisible.</summary>
    public TimeSpan? Delay { get; init; }

    /// <summary>The priority. A higher number is leased first.</summary>
    public int Priority { get; init; }

    /// <summary>A key under which only one job may wait at a time.</summary>
    public string? DeduplicationKey { get; init; }
}

/// <summary>A request for work.</summary>
/// <param name="Queue">The queue to lease from.</param>
/// <param name="MaximumCount">The most jobs to lease.</param>
/// <param name="VisibilityTimeout">How long the jobs stay invisible to other workers unless the lease is renewed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LeaseRequest(string Queue, int MaximumCount, TimeSpan VisibilityTimeout)
{
    /// <summary>The name of the worker, for diagnosis.</summary>
    public string? WorkerId { get; init; }

    /// <summary>Lease only jobs with this fair-share key.</summary>
    public string? FairShareKey { get; init; }
}

/// <summary>The proof that a worker holds a job. Every later call about the job passes it back.</summary>
/// <param name="Value">The opaque token the queue issued.</param>
public readonly record struct LeaseToken(string Value)
{
    /// <summary>True for the default value, which is no lease.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;
}

/// <summary>A job a worker holds for a while.</summary>
/// <param name="Job">The job.</param>
/// <param name="Token">The proof of the lease.</param>
/// <param name="Attempt">How many times the job has been leased, this time included.</param>
/// <param name="LeasedUntil">When the job becomes visible to other workers again.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LeasedJob(JobEnvelope Job, LeaseToken Token, int Attempt, DateTimeOffset LeasedUntil);

/// <summary>How full a queue is.</summary>
/// <param name="Queue">The queue.</param>
/// <param name="Ready">Jobs that can be leased now.</param>
/// <param name="Leased">Jobs a worker holds.</param>
/// <param name="Delayed">Jobs that are not yet visible.</param>
/// <param name="DeadLettered">Jobs that were given up on.</param>
/// <param name="OldestReadyAge">How long the oldest ready job has waited.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record QueueStats(string Queue, long Ready, long Leased, long Delayed, long DeadLettered, TimeSpan? OldestReadyAge = null);

/// <summary>A hint that a queue may have work. It is not a promise: the worker still leases to find out.</summary>
/// <param name="Queue">The queue.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record QueueSignal(string Queue);

/// <summary>
/// A queue of jobs. Delivery is at least once, so every handler is idempotent. A worker leases jobs, renews
/// the lease while it works, and then completes, abandons or dead-letters each one.
/// </summary>
public interface IJobQueue
{
    /// <summary>What the queue can do itself.</summary>
    QueueCapabilities Capabilities { get; }

    /// <summary>Adds a job.</summary>
    Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken);

    /// <summary>Leases up to the requested number of jobs. Returns none when the queue is empty.</summary>
    Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken);

    /// <summary>Extends a lease.</summary>
    /// <exception cref="Errors.PermanentPortException">The lease was lost.</exception>
    Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken);

    /// <summary>Removes a finished job.</summary>
    Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken);

    /// <summary>Gives a job back so that it is tried again, at once or after a delay.</summary>
    Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken);

    /// <summary>Gives up on a job and sets it aside for an operator.</summary>
    Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Gives a job back at once because the worker is stopping, not because the job failed. A queue that declares
    /// <see cref="QueueCapabilities.UncountedRelease"/> does not count the lease as an attempt, so a restart does
    /// not use up a job's attempts; any other queue gives the job back as <see cref="AbandonAsync"/> does.
    /// </summary>
    /// <exception cref="Errors.PermanentPortException">The lease was lost.</exception>
    Task ReleaseAsync(LeaseToken token, CancellationToken cancellationToken) => AbandonAsync(token, null, "released by a stopping worker", cancellationToken);

    /// <summary>How full a queue is.</summary>
    Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken);

    /// <summary>Yields a hint whenever the queue may have work. A queue without push signals yields on a timer.</summary>
    IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken);
}

/// <summary>A job a queue gave up on and set aside for an operator (design document 02, section 8.2).</summary>
/// <param name="Id">The queue's id of the dead letter, which re-driving or discarding it names.</param>
/// <param name="Job">The job, as it was enqueued.</param>
/// <param name="Attempts">How many times it was leased.</param>
/// <param name="Reason">Why it was set aside: the last error.</param>
/// <param name="EnqueuedAt">When it was first enqueued.</param>
/// <param name="DeadAt">When it was set aside.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DeadLetter(string Id, JobEnvelope Job, int Attempts, string Reason, DateTimeOffset EnqueuedAt, DateTimeOffset DeadAt)
{
    /// <summary>
    /// True when the stored payload is not a job envelope. <see cref="Job"/> then holds only what the queue keeps beside
    /// the payload (its queue, job id, job type and workspace), so that the letter can still be listed and discarded.
    /// </summary>
    public bool PayloadUnreadable { get; init; }
}

/// <summary>
/// The dead letters of a job queue, for the administration console (FR-ADM-002, NFR-AVAIL-009): a queue that keeps
/// what it set aside implements it beside <see cref="IJobQueue"/>, and an operator lists, re-drives or discards them.
/// </summary>
public interface IDeadLetterQueue
{
    /// <summary>The dead letters, newest first: of one queue or of all, after the id of the last one of a previous page.</summary>
    Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a dead letter back on its queue as a new job with its attempts reset, and removes it from the dead letters,
    /// in one step: a second call for the same id finds nothing. Returns the job put back, or null when there is no
    /// such dead letter.
    /// </summary>
    Task<JobEnvelope?> RedriveAsync(string id, CancellationToken cancellationToken);

    /// <summary>Removes a dead letter for good. False when there is no such dead letter.</summary>
    Task<bool> DiscardAsync(string id, CancellationToken cancellationToken);
}

/// <summary>
/// Something that happened in one module and that others may react to, in a form that crosses process
/// boundaries: a type name and a JSON payload.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record IntegrationEvent
{
    /// <summary>The unique id of the event. A subscriber uses it to ignore a repeat.</summary>
    public required string Id { get; init; }

    /// <summary>The kind of event, for example <c>knowledge.document.indexed</c>.</summary>
    public required string Type { get; init; }

    /// <summary>When it happened.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>The event data as JSON.</summary>
    public required string Payload { get; init; }

    /// <summary>The workspace it happened in, when it happened in one.</summary>
    public WorkspaceId? Workspace { get; init; }

    /// <summary>The trace the event belongs to, in W3C form.</summary>
    public string? TraceParent { get; init; }
}

/// <summary>
/// The payload of an integration event: a record a module declares in its contracts. Its type name is what
/// subscribers select on, so it is stable across releases.
/// </summary>
public interface IIntegrationEventPayload
{
    /// <summary>The stable name of the event type, such as <c>knowledge.document_added</c>.</summary>
    static abstract string EventType { get; }
}

/// <summary>Carries integration events between modules and hosts. Delivery is at least once.</summary>
public interface IEventBus
{
    /// <summary>Publishes an event to every subscription.</summary>
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken);

    /// <summary>
    /// Calls the handler for every event. Hosts that subscribe under the same name share the events between
    /// them. Disposing what is returned ends the subscription.
    /// </summary>
    IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler);
}

/// <summary>A lease on a named resource: while it is held, no other host holds it.</summary>
public interface ILease : IAsyncDisposable
{
    /// <summary>The resource the lease is on.</summary>
    string Resource { get; }

    /// <summary>
    /// A number that grows with every grant of the lease. A holder passes it with its writes, so that a
    /// store can refuse a write from a holder that has been superseded.
    /// </summary>
    long FencingToken { get; }

    /// <summary>False once the lease has expired or been released.</summary>
    bool IsHeld { get; }

    /// <summary>Extends the lease, and says whether it is still held.</summary>
    Task<bool> RenewAsync(TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Gives the lease up.</summary>
    Task ReleaseAsync(CancellationToken cancellationToken);
}

/// <summary>Grants leases, so that only one host at a time does a piece of work.</summary>
public interface ILeaseProvider
{
    /// <summary>Takes the lease if nobody holds it, and returns null otherwise.</summary>
    Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken);
}
