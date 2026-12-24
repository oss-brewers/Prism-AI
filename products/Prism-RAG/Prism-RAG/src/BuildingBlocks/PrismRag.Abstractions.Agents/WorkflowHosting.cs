using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Agents;

/// <summary>
/// The workflow host port (ADR-028; design document 03, section 7.7; document 04, section 6.7): it executes runs and
/// keeps them durable. The caller chooses the run id. A host stores every event with a gap-free sequence before it
/// delivers it, keeps pending requests, holds a run on one replica at a time, and takes over a run whose replica died
/// from its last checkpoint. A run of another workspace is, to every method, a run that does not exist.
/// </summary>
public interface IWorkflowHost
{
    /// <summary>What the host is and what it offers beyond the contract.</summary>
    WorkflowHostDescriptor Descriptor { get; }

    /// <summary>Starts a run. A second start with the same run id is ignored.</summary>
    Task StartAsync(HostStartRequest request, CancellationToken cancellationToken);

    /// <summary>Answers a pending request of a run; the run continues on any replica. A reply to a request that is not pending changes nothing.</summary>
    Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken cancellationToken);

    /// <summary>Cancels a run that is running, waiting to run or suspended. A run at rest otherwise is left as it is.</summary>
    Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken);

    /// <summary>
    /// Ends a suspended run that waited longer than it may (design document 04, section 6.1): it stores
    /// <c>run.expired</c>, drops the requests it waited for and rests expired. A run that is not suspended is left as it
    /// is, so that a reply that came first wins.
    /// </summary>
    Task ExpireAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken);

    /// <summary>The stored events of a run after the sequence, then the live ones, until the run rests.</summary>
    IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, CancellationToken cancellationToken);

    /// <summary>Where a run stands, or null for a run that does not exist.</summary>
    Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken);

    /// <summary>Whether the host can execute runs.</summary>
    Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken);
}

/// <summary>What a workflow host offers beyond the contract. Nothing in the platform depends on them.</summary>
[Flags]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name of the design.")]
public enum WorkflowHostCapabilities
{
    /// <summary>Nothing beyond the contract.</summary>
    None = 0,

    /// <summary>Approval gates set per workspace outside the workflow.</summary>
    ApprovalPolicies = 1,

    /// <summary>An operations interface of the host's own that can show and act on runs.</summary>
    ExternalOperations = 2,

    /// <summary>Running a finished run again.</summary>
    Rerun = 4,
}

/// <summary>What a workflow host is.</summary>
/// <param name="Id">The id of the host, for example <c>workflowhost.inprocess</c>.</param>
/// <param name="Capabilities">What it offers beyond the contract.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WorkflowHostDescriptor(string Id, WorkflowHostCapabilities Capabilities = WorkflowHostCapabilities.None);

/// <summary>Where a run begins.</summary>
public enum HostStartMode
{
    /// <summary>At once, in the process that starts it, so that its first events arrive without delay.</summary>
    Interactive = 0,

    /// <summary>On any replica with the <c>runs</c> role.</summary>
    Detached = 1,
}

/// <summary>What a run executes, as the <c>kind</c> column of <c>runs</c> records it.</summary>
public enum RunKind
{
    /// <summary>An agent or conversation workflow.</summary>
    Agent = 0,

    /// <summary>An ingestion pipeline.</summary>
    Pipeline = 1,

    /// <summary>A knowledge compilation.</summary>
    Compile = 2,

    /// <summary>A child run of an iteration.</summary>
    IterationChild = 3,
}

/// <summary>What a host stores of a workflow: never the graph, which <see cref="IWorkflowSource"/> builds again from this.</summary>
/// <param name="DefinitionId">The definition, such as an agent or a pipeline.</param>
/// <param name="VersionHash">The hash of the definition version.</param>
/// <param name="Kind">What the run executes.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WorkflowRef(string DefinitionId, string VersionHash, RunKind Kind);

/// <summary>A run to start.</summary>
public sealed record HostStartRequest
{
    /// <summary>A run to start.</summary>
    /// <exception cref="ArgumentException">The run id or the workspace is empty, or the workflow reference has no definition.</exception>
    public HostStartRequest(RunId run, WorkspaceId workspace, WorkflowRef workflow, JsonElement input, HostStartMode mode)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (run.IsEmpty)
        {
            throw new ArgumentException("A run to start needs a run id.", nameof(run));
        }

        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A run to start needs a workspace.", nameof(workspace));
        }

        if (string.IsNullOrWhiteSpace(workflow.DefinitionId))
        {
            throw new ArgumentException("A run to start needs a workflow reference with a definition.", nameof(workflow));
        }

        Run = run;
        Workspace = workspace;
        Workflow = workflow;
        Input = input;
        Mode = mode;
    }

    /// <summary>The run id, chosen by the caller.</summary>
    public RunId Run { get; }

    /// <summary>The workspace the run belongs to.</summary>
    public WorkspaceId Workspace { get; }

    /// <summary>The workflow.</summary>
    public WorkflowRef Workflow { get; }

    /// <summary>The input of the workflow's start executor.</summary>
    public JsonElement Input { get; }

    /// <summary>Where the run begins.</summary>
    public HostStartMode Mode { get; }
}

/// <summary>The answer to a pending request.</summary>
/// <param name="RequestId">The request it answers.</param>
/// <param name="Payload">The answer, as the node that asked expects it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HostReply(string RequestId, JsonElement Payload);

/// <summary>One stored event of a run, in a form that survives a process.</summary>
/// <param name="Run">The run.</param>
/// <param name="Sequence">Its place among the events of the run: 1 for the first, without gaps.</param>
/// <param name="At">When it was stored.</param>
/// <param name="Kind">What happened; one of <see cref="HostEventKinds"/>, or a kind this version does not know, which is kept.</param>
/// <param name="ExecutorId">The executor it concerns, if any.</param>
/// <param name="Payload">What else is known, as JSON.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HostEvent(RunId Run, long Sequence, DateTimeOffset At, string Kind, string? ExecutorId, JsonElement Payload);

/// <summary>The kinds of host events (design document 04, section 6.7).</summary>
public static class HostEventKinds
{
    /// <summary>The run began.</summary>
    public const string RunStarted = "run.started";

    /// <summary>A superstep began.</summary>
    public const string SuperstepStarted = "superstep.started";

    /// <summary>A superstep ended.</summary>
    public const string SuperstepCompleted = "superstep.completed";

    /// <summary>An executor was given a message.</summary>
    public const string ExecutorInvoked = "executor.invoked";

    /// <summary>An executor finished with a message.</summary>
    public const string ExecutorCompleted = "executor.completed";

    /// <summary>An executor failed.</summary>
    public const string ExecutorFailed = "executor.failed";

    /// <summary>The run failed.</summary>
    public const string RunFailed = "run.failed";

    /// <summary>An update of an agent's response.</summary>
    public const string AgentUpdate = "agent.update";

    /// <summary>The workflow asks for outside input; the payload carries <c>requestId</c>, <c>portId</c> and <c>data</c>.</summary>
    public const string Request = "request";

    /// <summary>Another workflow event; the payload carries its <c>type</c> and <c>data</c>.</summary>
    public const string Custom = "custom";

    /// <summary>The workflow yielded an output.</summary>
    public const string RunOutput = "run.output";

    /// <summary>The run was cancelled.</summary>
    public const string RunCancelled = "run.cancelled";

    /// <summary>The run waits for outside input, and no process holds it.</summary>
    public const string RunSuspended = "run.suspended";

    /// <summary>The run continues after a suspension or on another replica.</summary>
    public const string RunResumed = "run.resumed";

    /// <summary>The run waited longer than it may.</summary>
    public const string RunExpired = "run.expired";

    /// <summary>Every kind this version knows.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        RunStarted, SuperstepStarted, SuperstepCompleted, ExecutorInvoked, ExecutorCompleted, ExecutorFailed, RunFailed, AgentUpdate,
        Request, Custom, RunOutput, RunCancelled, RunSuspended, RunResumed, RunExpired,
    ];
}

/// <summary>Where a run stands.</summary>
public enum HostRunStatus
{
    /// <summary>Started detached or answered, and waiting for a replica.</summary>
    Pending = 0,

    /// <summary>Executing on a replica.</summary>
    Running = 1,

    /// <summary>Waiting for outside input; no process holds it.</summary>
    Suspended = 2,

    /// <summary>Finished.</summary>
    Completed = 3,

    /// <summary>Failed.</summary>
    Failed = 4,

    /// <summary>Cancelled.</summary>
    Cancelled = 5,

    /// <summary>Suspended longer than it may wait, and ended.</summary>
    Expired = 6,
}

/// <summary>A request of a run that waits for an answer.</summary>
/// <param name="RequestId">The id a reply names.</param>
/// <param name="PortId">The request port that asked.</param>
/// <param name="Payload">What it asked, as JSON.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HostPendingRequest(string RequestId, string PortId, JsonElement Payload);

/// <summary>Where a run stands, as the host knows it.</summary>
/// <param name="Run">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Status">Its status.</param>
/// <param name="LastSequence">The sequence of its last stored event, or 0.</param>
/// <param name="Pending">Its requests that wait for an answer.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HostRunState(RunId Run, WorkspaceId Workspace, HostRunStatus Status, long LastSequence, IReadOnlyList<HostPendingRequest> Pending)
{
    /// <summary>True when the run is at rest: suspended, completed, failed, cancelled or expired.</summary>
    public bool IsResting => Status is HostRunStatus.Suspended or HostRunStatus.Completed or HostRunStatus.Failed or HostRunStatus.Cancelled or HostRunStatus.Expired;
}

/// <summary>Builds the graph of a run for a start, a resume or a recovery. <c>PrismRag.AI</c> implements it; a host calls it.</summary>
public interface IWorkflowSource
{
    /// <summary>
    /// The workflow the reference names, built for one execution of a run of the workspace. The run is named so that its
    /// nodes can keep large values and start child runs under it; a workflow is built for one run and never shared.
    /// </summary>
    ValueTask<Workflow> BuildAsync(WorkflowRef reference, RunId run, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>Told whenever a run comes to rest, at least once for each rest. <c>PrismRag.AI</c> implements it; a host calls it.</summary>
public interface IHostRunObserver
{
    /// <summary>The run has come to rest in the given state.</summary>
    ValueTask OnRestingAsync(HostRunState state, CancellationToken cancellationToken);
}

/// <summary>Writes host events as JSON and reads them back, without reflection.</summary>
public static class HostEventSerializer
{
    /// <summary>The event as JSON text.</summary>
    public static string Serialize(HostEvent hostEvent) => JsonSerializer.Serialize(hostEvent, HostEventJsonContext.Default.HostEvent);

    /// <summary>The event the JSON text holds.</summary>
    /// <exception cref="JsonException">The text is not a host event.</exception>
    public static HostEvent Deserialize(string json) =>
        JsonSerializer.Deserialize(json, HostEventJsonContext.Default.HostEvent) ?? throw new JsonException("The JSON is null, not a host event.");
}

/// <summary>The source-generated metadata of <see cref="HostEvent"/>.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(HostEvent))]
internal sealed partial class HostEventJsonContext : JsonSerializerContext;
