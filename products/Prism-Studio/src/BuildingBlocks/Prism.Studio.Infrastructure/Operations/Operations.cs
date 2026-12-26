namespace Prism.Studio.Infrastructure.Operations;

/// <summary>A long-running operation as a caller follows it (L09, section 3.7): a workspace's creation or deletion, an audit export.</summary>
/// <param name="Id">The operation.</param>
/// <param name="Kind"><c>workspace-create</c>, <c>workspace-delete</c>, <c>workspace-suspend</c>, <c>workspace-resume</c>, <c>audit-export</c>.</param>
/// <param name="State"><c>queued</c>, <c>running</c>, <c>succeeded</c> or <c>failed</c>.</param>
/// <param name="CreatedAt">When it was asked for.</param>
public sealed record OperationView(Guid Id, string Kind, string State, DateTimeOffset CreatedAt)
{
    /// <summary>How far it has come, from 0 to 1, when that is known.</summary>
    public double? Progress { get; init; }

    /// <summary>What it produced, once it has succeeded: for an export, the link of its file.</summary>
    public object? Result { get; init; }

    /// <summary>Why it failed.</summary>
    public OperationError? Error { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>Why an operation failed: an error's code and a sentence, never an exception's message.</summary>
public sealed record OperationError(string Code, string Message);

/// <summary>A module's operations, found by identifier for <c>GET /operations/{id}</c> (design 08, section 2.5): each module reads its own, so that
/// the route reads no module's tables. A source answers null for an operation that is not its own, or that the caller may not see.</summary>
public interface IOperationSource
{
    /// <summary>The operation of the workspace, as the ambient caller may see it.</summary>
    ValueTask<OperationView?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct);
}

/// <summary>The states of an operation.</summary>
public static class OperationStates
{
    /// <summary>Waiting to start.</summary>
    public const string Queued = "queued";

    /// <summary>Under way.</summary>
    public const string Running = "running";

    /// <summary>Done.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>Ended without its result.</summary>
    public const string Failed = "failed";
}
