using System.Text.Json;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Nodes.Execution;

/// <summary>How a child run of a node ended.</summary>
public enum ChildRunStatus
{
    /// <summary>It finished.</summary>
    Completed = 0,

    /// <summary>It failed.</summary>
    Failed = 1,

    /// <summary>It was cancelled.</summary>
    Cancelled = 2,
}

/// <summary>What a failed child does to its parent.</summary>
public enum ChildFailurePolicy
{
    /// <summary>The parent node fails.</summary>
    FailParent = 0,

    /// <summary>The child's result is null and its failure is listed.</summary>
    CollectError = 1,
}

/// <summary>A child run to start: the workflow, as an artefact (a container's body is its flow's version and the container), and its input.</summary>
/// <param name="Workflow">The workflow.</param>
/// <param name="Input">The child's input.</param>
public sealed record ChildRun(ArtefactRef Workflow, JsonElement Input);

/// <summary>How the children of one node run.</summary>
/// <param name="Concurrency">How many at once; 0 and 1 one after another.</param>
/// <param name="FailurePolicy">What a failed child does.</param>
public sealed record ChildRunOptions(int Concurrency, ChildFailurePolicy FailurePolicy)
{
    /// <summary>The parent node's step, so that a node in a loop starts its children again on each activation and once on a replay.</summary>
    public int Step { get; init; }
}

/// <summary>How one child ended, with its outputs.</summary>
/// <param name="Index">Its place among the node's children.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Outputs">Its outputs.</param>
public sealed record ChildRunResult(int Index, ChildRunStatus Status, JsonElement Outputs)
{
    /// <summary>Whether it finished.</summary>
    public bool Succeeded => Status == ChildRunStatus.Completed;

    /// <summary>Why it did not.</summary>
    public string? Error { get; init; }
}

/// <summary>A child failed, and the parent fails with it.</summary>
public sealed class ChildRunFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ChildRunFailedException()
        : base("A child run failed.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ChildRunFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ChildRunFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for the child that failed.</summary>
    public ChildRunFailedException(ChildRunResult child)
        : base($"The child run {child?.Index} ended {child?.Status}.") => Child = child;

    /// <summary>The child that failed.</summary>
    public ChildRunResult? Child { get; }
}

/// <summary>Starts a node's child runs and waits for them, so that a resumed parent re-attaches to the children it started (L05, section 4.1; T7.3
/// implements it over Prism AI Workflow's instances, with the idempotency key <c>&lt;run&gt;/&lt;node&gt;/&lt;index&gt;</c>).</summary>
public interface IChildRunCoordinator
{
    /// <summary>Runs the children of a node of a run.</summary>
    Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options,
        CancellationToken cancellationToken);
}

/// <summary>Where the pack keeps a value too large for the workflow's state (L05, section 4.2), and the files nodes make: blobs of a workspace by key.</summary>
public interface IRunBlobStore
{
    /// <summary>Writes a blob.</summary>
    ValueTask PutAsync(WorkspaceId workspace, string key, ReadOnlyMemory<byte> content, string mediaType, CancellationToken cancellationToken);

    /// <summary>Reads a blob; null when there is none.</summary>
    ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string key, CancellationToken cancellationToken);
}

/// <summary>The codes and settings the pack's nodes share.</summary>
public static class NodeCodes
{
    /// <summary>A node whose type is not available in this host yet, or which needs what this host does not have.</summary>
    public const string Unavailable = "node.unavailable";

    /// <summary>An integer setting of a node's configuration, within its bounds; the fallback when it is not one.</summary>
    public static int Integer(JsonElement config, string property, int fallback) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : fallback;
}
