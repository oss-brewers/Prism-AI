using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A long-running operation of a tenant's life, recorded in <c>operations</c> so that it finishes after a restart (design 02, sections
/// 4.9 and 10). Each part it completes is written to <see cref="Progress"/>, so that a part done before a restart is not done again, and the
/// operation is complete only when every part has confirmed.</summary>
public sealed record OperationRecord
{
    /// <summary>The tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The operation.</summary>
    public required OperationId Id { get; init; }

    /// <summary>What it does.</summary>
    public required OperationKind Kind { get; init; }

    /// <summary>Where it stands.</summary>
    public required OperationState State { get; init; }

    /// <summary>What the operation acts on within the tenant, such as a session or a user; none for the tenant itself.</summary>
    public string? Target { get; init; }

    /// <summary>The parts done, by name, with what each reported (identifiers and counts, never content).</summary>
    public IReadOnlyDictionary<string, string> Progress { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Who requested it.</summary>
    public required string RequestedBy { get; init; }

    /// <summary>When it was requested.</summary>
    public required DateTimeOffset RequestedAt { get; init; }

    /// <summary>When it may start: the end of a deletion's grace period; at once when null.</summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>When it must be complete: a deletion's deadline; none when null.</summary>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>When it completed, failed or was withdrawn.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Why it failed, when it did: a code and a message that name no content.</summary>
    public string? Error { get; init; }

    /// <summary>Whether it has not completed and its deadline has passed (design 02, section 10: an operator must learn of it).</summary>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is overdue.</returns>
    public bool IsOverdue(DateTimeOffset now) => State is OperationState.Pending or OperationState.Running or OperationState.Failed && Deadline is { } deadline && now > deadline;
}

/// <summary>The kinds of operation (design 02, section 4.9).</summary>
public enum OperationKind
{
    /// <summary>The deletion of a tenant's data (TEN-8).</summary>
    TenantDeletion,

    /// <summary>The export of a tenant's data (TEN-9).</summary>
    TenantExport,

    /// <summary>The deletion of a session, its runs and their files (MEM-6).</summary>
    SessionDeletion,

    /// <summary>The deletion of a user's data or memory (MEM-6).</summary>
    UserMemoryDeletion,
}

/// <summary>Where an operation stands.</summary>
public enum OperationState
{
    /// <summary>Requested; not started, or waiting for its grace period to pass.</summary>
    Pending,

    /// <summary>Started; some parts may be done.</summary>
    Running,

    /// <summary>Every part has confirmed.</summary>
    Completed,

    /// <summary>A part failed; the next attempt starts again from the parts not done.</summary>
    Failed,

    /// <summary>Withdrawn before it started (a deletion within its grace period).</summary>
    Withdrawn,
}

/// <summary>An operation to record.</summary>
public sealed record NewOperation
{
    /// <summary>The operation.</summary>
    public required OperationId Id { get; init; }

    /// <summary>What it does.</summary>
    public required OperationKind Kind { get; init; }

    /// <summary>What it acts on within the tenant; none for the tenant itself.</summary>
    public string? Target { get; init; }

    /// <summary>Its state when recorded: pending, or completed for an operation done at once.</summary>
    public OperationState State { get; init; } = OperationState.Pending;

    /// <summary>The parts done when recorded.</summary>
    public IReadOnlyDictionary<string, string>? Progress { get; init; }

    /// <summary>Who requested it.</summary>
    public required string RequestedBy { get; init; }

    /// <summary>When it was requested.</summary>
    public required DateTimeOffset RequestedAt { get; init; }

    /// <summary>When it may start; at once when null.</summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>When it must be complete; none when null.</summary>
    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>A change of an operation's state and progress.</summary>
public sealed record OperationUpdate
{
    /// <summary>The new state.</summary>
    public required OperationState State { get; init; }

    /// <summary>The parts done, which replace those recorded; unchanged when null.</summary>
    public IReadOnlyDictionary<string, string>? Progress { get; init; }

    /// <summary>When it completed, failed or was withdrawn.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }
}
