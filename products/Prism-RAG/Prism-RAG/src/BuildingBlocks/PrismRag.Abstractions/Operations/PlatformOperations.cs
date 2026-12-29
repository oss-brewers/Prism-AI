using PrismRag.SharedKernel;

namespace PrismRag.Abstractions.Operations;

/// <summary>
/// Long-running operations (design document 02, section 4.10): work a request starts and a client follows at
/// <c>/rag/v1/operations/{id}</c>, such as the deletion of a workspace. Each belongs to the workspace it was started in.
/// </summary>
public interface IOperationTracker
{
    /// <summary>Starts an operation of the kind given in the current workspace, about the resource given, if any.</summary>
    Task<Guid> StartAsync(string kind, string? resource, CancellationToken cancellationToken);

    /// <summary>Records progress, from 0 to 100, with an optional message.</summary>
    Task ReportAsync(Guid operation, int percent, string? message, CancellationToken cancellationToken);

    /// <summary>Marks the operation succeeded, with its result as JSON text, if any.</summary>
    Task CompleteAsync(Guid operation, string? result, CancellationToken cancellationToken);

    /// <summary>Marks the operation failed, with the error that ended it.</summary>
    Task FailAsync(Guid operation, Error error, CancellationToken cancellationToken);
}

/// <summary>An operation as a client follows it.</summary>
/// <param name="Id">The operation's id.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Status">Where it stands: <c>running</c>, <c>succeeded</c> or <c>failed</c>.</param>
/// <param name="Progress">From 0 to 100.</param>
/// <param name="Message">The last message of its progress.</param>
/// <param name="Resource">The resource it is about, if any.</param>
/// <param name="Result">Its result, as JSON text, once it has succeeded.</param>
/// <param name="ErrorCode">The code of the error that ended it, once it has failed.</param>
/// <param name="ErrorMessage">The message of that error.</param>
/// <param name="CreatedAt">When it started.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record OperationResponse(Guid Id, string Kind, string Status, int Progress, string? Message, string? Resource, string? Result, string? ErrorCode, string? ErrorMessage, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The stable codes of the operation errors.</summary>
public static class OperationErrorCodes
{
    /// <summary>The operation does not exist in this workspace.</summary>
    public const string NotFound = "operation.not_found";
}

/// <summary>The stable codes of the platform administration's errors (WP-9.2).</summary>
public static class AdministrationErrorCodes
{
    /// <summary>No dead letter has this id, or the queue keeps none.</summary>
    public const string DeadLetterNotFound = "job.dead_letter_not_found";
}
