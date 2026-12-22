using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Messaging;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>Where a run stands, as the product shows it (design document 04, section 6.1).</summary>
public enum RunStatus
{
    /// <summary>Started detached; no replica has taken it yet.</summary>
    Queued = 0,

    /// <summary>A replica executes it.</summary>
    Running = 1,

    /// <summary>It waits for an input or an approval, and no process holds it.</summary>
    Suspended = 2,

    /// <summary>It finished with its outputs.</summary>
    Succeeded = 3,

    /// <summary>A node failed and no policy handled it, or a limit was exceeded.</summary>
    Failed = 4,

    /// <summary>It was cancelled.</summary>
    Cancelled = 5,

    /// <summary>It waited longer than its suspension limit.</summary>
    Expired = 6,
}

/// <summary>What starts a run.</summary>
/// <param name="Workspace">The workspace the run belongs to.</param>
/// <param name="Workflow">The definition version to run.</param>
/// <param name="Input">The run's input, kept in the workflow state for Begin to read.</param>
public sealed record RunRequest(WorkspaceId Workspace, WorkflowRef Workflow, JsonElement Input)
{
    /// <summary>The run's id, when the caller chose it (a child run's is derived from its parent's); a new id otherwise.</summary>
    public RunId? Run { get; init; }

    /// <summary>The run that started this one, for a child run.</summary>
    public RunId? ParentRun { get; init; }

    /// <summary>The agent session the run belongs to, for an agent run.</summary>
    public Guid? Session { get; init; }

    /// <summary>What started the run, such as <c>ingestion</c>, <c>chat</c> or <c>schedule</c>.</summary>
    public string? Trigger { get; init; }

    /// <summary>How deep the run is among child runs: 0 for a run started on its own, one more than its parent's for a child.</summary>
    public int Depth { get; init; }
}

/// <summary>An answer to a request the run is waiting for.</summary>
/// <param name="RequestId">The request.</param>
/// <param name="Payload">The answer.</param>
public sealed record ExternalReply(string RequestId, JsonElement Payload);

/// <summary>
/// A public run event (document 05 of the product specification, section 4.2), projected from the events the host
/// stores. <paramref name="Sequence"/> is the host's, so that a stream resumes after the last event a client saw.
/// </summary>
/// <param name="Run">The run.</param>
/// <param name="Sequence">The position in the run's stream.</param>
/// <param name="At">When it happened.</param>
/// <param name="Type">One of <see cref="RunEventTypes"/>.</param>
/// <param name="NodeId">The canvas node it concerns, for the events of one.</param>
/// <param name="Data">What the event carries.</param>
public sealed record RunEvent(RunId Run, long Sequence, DateTimeOffset At, string Type, string? NodeId, JsonElement Data);

/// <summary>The types of the public run events.</summary>
public static class RunEventTypes
{
    /// <summary>The run began.</summary>
    public const string RunStarted = "run.started";

    /// <summary>A node began.</summary>
    public const string NodeStarted = "node.started";

    /// <summary>A node finished.</summary>
    public const string NodeCompleted = "node.completed";

    /// <summary>A node failed.</summary>
    public const string NodeFailed = "node.failed";

    /// <summary>A piece of an answer.</summary>
    public const string ContentDelta = "content.delta";

    /// <summary>A piece of the model's reasoning.</summary>
    public const string ReasoningDelta = "reasoning.delta";

    /// <summary>A tool call began.</summary>
    public const string ToolStarted = "tool.started";

    /// <summary>A tool call finished.</summary>
    public const string ToolCompleted = "tool.completed";

    /// <summary>The run waits for an input.</summary>
    public const string InputRequested = "input.requested";

    /// <summary>The run waits for an approval.</summary>
    public const string ApprovalRequested = "approval.requested";

    /// <summary>A file the run made.</summary>
    public const string Attachment = "attachment";

    /// <summary>The run waits and no process holds it.</summary>
    public const string RunSuspended = "run.suspended";

    /// <summary>The run continued after a reply or a takeover.</summary>
    public const string RunResumed = "run.resumed";

    /// <summary>The run finished, with its outputs. Emitted once, when the run rests completed.</summary>
    public const string RunCompleted = "run.completed";

    /// <summary>The run failed.</summary>
    public const string RunFailed = "run.failed";

    /// <summary>The run was cancelled.</summary>
    public const string RunCancelled = "run.cancelled";

    /// <summary>The run waited longer than its suspension limit.</summary>
    public const string RunExpired = "run.expired";
}

/// <summary>
/// The single entry point for executing compiled workflows: agent runs, pipeline runs and compilation runs alike
/// (design document 04, section 6). It reaches execution only through <see cref="IWorkflowHost"/>.
/// </summary>
public interface IWorkflowRunService
{
    /// <summary>Starts a run in this process and streams its events to the caller until it rests.</summary>
    IAsyncEnumerable<RunEvent> StartAsync(RunRequest request, CancellationToken cancellationToken);

    /// <summary>Starts a run for a replica with the <c>runs</c> role, and returns its id.</summary>
    Task<RunId> StartDetachedAsync(RunRequest request, CancellationToken cancellationToken);

    /// <summary>Answers a request of a suspended run, which resumes; streams its events from there until it rests again.</summary>
    IAsyncEnumerable<RunEvent> ResumeAsync(RunId run, ExternalReply reply, CancellationToken cancellationToken);

    /// <summary>Replays the run's events after a sequence, then follows them until it rests. The run is the current workspace's.</summary>
    IAsyncEnumerable<RunEvent> ObserveAsync(RunId run, long afterSequence, CancellationToken cancellationToken);

    /// <summary>Asks the run to stop. The run is the current workspace's.</summary>
    Task CancelAsync(RunId run, CancellationToken cancellationToken);
}

/// <summary>
/// Where the canvas of a definition version comes from, for one kind of run: the built-in pipelines (Ingestion), agent
/// versions (Agents), compilation templates. The run service compiles what it returns.
/// </summary>
public interface IRunDefinitionSource
{
    /// <summary>The kind of run whose definitions it holds.</summary>
    RunKind Kind { get; }

    /// <summary>The canvas of the definition version, or null when there is none.</summary>
    ValueTask<CanvasDocument?> FindAsync(WorkflowRef workflow, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>A run came to its end: it succeeded, failed, was cancelled or expired. Published through the outbox.</summary>
/// <param name="Run">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="DefinitionId">The definition it ran.</param>
/// <param name="Status">How it ended.</param>
public sealed record RunCompleted(RunId Run, WorkspaceId Workspace, RunKind Kind, string DefinitionId, RunStatus Status) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "ai.run_completed";
}

/// <summary>A run suspended: it waits for input or an approval (FR-API-040, <c>run.suspended</c>). Published through the outbox.</summary>
/// <param name="Run">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="DefinitionId">The definition it runs.</param>
public sealed record RunSuspended(RunId Run, WorkspaceId Workspace, RunKind Kind, string DefinitionId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "ai.run_suspended";
}
