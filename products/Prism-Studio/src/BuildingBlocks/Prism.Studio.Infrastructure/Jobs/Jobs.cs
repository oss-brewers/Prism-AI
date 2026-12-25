using System.Text.Json;

namespace Prism.Studio.Infrastructure.Jobs;

/// <summary>A job to enqueue: a queue, a kind, a payload, and when it may start (L11, section 3). A job belongs to the workspace of the scope
/// it is enqueued in, or to none in a system scope; <see cref="FairKey"/> spreads the queue's capacity across workspaces.</summary>
public sealed record JobRequest(string Queue, string Kind, JsonElement Payload)
{
    /// <summary>When the job may start; now when null.</summary>
    public DateTimeOffset? AvailableAt { get; init; }

    /// <summary>The key that fairness is computed over; the workspace when null.</summary>
    public string? FairKey { get; init; }

    /// <summary>The trace context the job's work continues.</summary>
    public string? TraceParent { get; init; }
}

/// <summary>A job a worker has leased.</summary>
public sealed record LeasedJob(Guid Id, string? Workspace, string Queue, string Kind, JsonElement Payload, int Attempts, string? TraceParent, DateTimeOffset LeaseUntil);

/// <summary>The job queue: a table of Studio's own (L02, section 7), leased with <c>FOR UPDATE SKIP LOCKED</c>, fair across workspaces.</summary>
public interface IJobQueue
{
    /// <summary>Enqueues a job, in the ambient workspace scope.</summary>
    ValueTask<Guid> EnqueueAsync(JobRequest job, CancellationToken ct);

    /// <summary>Leases up to <paramref name="limit"/> ready jobs of a queue for <paramref name="leaseFor"/>, taking at most one job of each fair
    /// key in a round before taking a second, so that one busy workspace cannot starve the others.</summary>
    ValueTask<IReadOnlyList<LeasedJob>> LeaseAsync(string queue, string worker, int limit, TimeSpan leaseFor, CancellationToken ct);

    /// <summary>Extends the lease of a job this worker holds. False when the lease was lost.</summary>
    ValueTask<bool> RenewAsync(Guid job, string worker, TimeSpan leaseFor, CancellationToken ct);

    /// <summary>Marks a leased job done. False when the lease was lost, so that a worker that lost its lease cannot complete another's.</summary>
    ValueTask<bool> CompleteAsync(Guid job, string worker, CancellationToken ct);

    /// <summary>Returns a failed job to the queue for a retry at <paramref name="retryAt"/>, or marks it dead when <paramref name="retryAt"/> is null.</summary>
    ValueTask<bool> FailAsync(Guid job, string worker, DateTimeOffset? retryAt, CancellationToken ct);
}

/// <summary>A named singleton held by one instance at a time (L11, section 3): <c>INSERT … ON CONFLICT (name) DO UPDATE … WHERE until &lt; now()</c>.</summary>
public interface ILeaseStore
{
    /// <summary>Takes the lease, or renews it when this holder has it. False when another holder has it and it has not run out.</summary>
    ValueTask<bool> TryAcquireAsync(string name, string holder, TimeSpan duration, CancellationToken ct);

    /// <summary>Gives the lease up, when this holder has it.</summary>
    ValueTask ReleaseAsync(string name, string holder, CancellationToken ct);
}
