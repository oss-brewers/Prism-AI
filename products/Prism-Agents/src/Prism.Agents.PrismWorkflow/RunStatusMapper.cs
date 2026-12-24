using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The status a caller sees of a run on Prism AI Workflow (design 08, section 3.5): Prism AI Workflow's record is the authority, and
/// each <see cref="InstanceStatus"/>, with its sub-states, maps to one <see cref="RunStatus"/>. An end that Prism AI Workflow decided maps to its
/// <see cref="RunEndReason"/> and error; one that the engine decided is the run record's.</summary>
internal static class RunStatusMapper
{
    /// <summary>The terminal reason Prism AI Workflow gives an instance whose version is no longer resolvable.</summary>
    public const string VersionUnavailable = "WorkflowVersionUnavailable";

    /// <summary>The terminal reason Prism AI Workflow gives an instance whose approval expired with a dead stop.</summary>
    public const string ApprovalExpiredReason = "ApprovalExpired";

    /// <summary>The run status of an instance status. An unknown status is reported as running, the state from which a run can still be
    /// cancelled, and <paramref name="unknown"/> says so, for the caller to log.</summary>
    public static RunStatus Status(InstanceStatus status, out bool unknown)
    {
        unknown = false;
        switch (status)
        {
            case InstanceStatus.Pending:
            case InstanceStatus.Dispatchable:
            case InstanceStatus.RetryScheduled:
                return RunStatus.Pending;
            case InstanceStatus.Running:
                return RunStatus.Running;
            case InstanceStatus.AwaitingApproval:
                return RunStatus.WaitingForApproval;
            case InstanceStatus.AwaitingInput:
                return RunStatus.WaitingForInput;
            case InstanceStatus.Suspended:
                return RunStatus.Suspended;
            case InstanceStatus.Completed:
                return RunStatus.Completed;
            case InstanceStatus.Failed:
            case InstanceStatus.DeadStopped:
                return RunStatus.Failed;
            case InstanceStatus.Cancelled:
                return RunStatus.Cancelled;
            default:
                unknown = true;
                return RunStatus.Running;
        }
    }

    /// <summary>The end of an instance that Prism AI Workflow ended, where the engine wrote none: retries exhausted, a version that is gone,
    /// an approval's dead stop, a checkpoint that cannot be read (<see cref="CorruptCheckpointHandler"/>), a cancellation. Null for a status that
    /// is not terminal, and for a completed instance, whose end the engine wrote in the step's commit.</summary>
    public static RunCompletion? End(InstanceStatus status, string? terminalReason) => status switch
    {
        InstanceStatus.DeadStopped when string.Equals(terminalReason, VersionUnavailable, StringComparison.Ordinal) => Failed(RunEndReason.AgentVersionUnavailable,
            AgentErrorCodes.AgentVersionUnavailable, "The version of the agent that the run started with is no longer available on any instance of the host."),
        InstanceStatus.DeadStopped when string.Equals(terminalReason, ApprovalExpiredReason, StringComparison.Ordinal) => Failed(RunEndReason.ApprovalExpired,
            AgentErrorCodes.ApprovalExpired, "Nobody decided an approval of the run in time, and its rule ends the run when that happens."),
        InstanceStatus.DeadStopped when terminalReason?.Contains(AgentErrorCodes.CheckpointCorrupt, StringComparison.Ordinal) == true => Failed(RunEndReason.HostFailed,
            AgentErrorCodes.CheckpointCorrupt, "The run's checkpoint cannot be read, nor the one before it: " + terminalReason),
        InstanceStatus.DeadStopped => Failed(RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted,
            "The host stopped the run: " + (terminalReason ?? "no reason was given.")),
        InstanceStatus.Failed => Failed(RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted,
            "The host gave the run up after its last attempt: " + (terminalReason ?? "no reason was given.")),
        InstanceStatus.Cancelled => Cancelled(terminalReason),
        _ => null,
    };

    /// <summary>The end of a cancelled run.</summary>
    public static RunCompletion Cancelled(string? reason) => new()
    {
        Status = RunStatus.Cancelled,
        Reason = RunEndReason.Cancelled,
        Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, reason is null ? "The run was cancelled." : $"The run was cancelled: {reason}"),
    };

    private static RunCompletion Failed(RunEndReason reason, string code, string message) =>
        new() { Status = RunStatus.Failed, Reason = reason, Error = AgentErrorCatalogue.Create(code, message) };
}
