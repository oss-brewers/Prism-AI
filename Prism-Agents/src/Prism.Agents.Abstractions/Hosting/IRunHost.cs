using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting;

/// <summary>What an application asks of a run host (design 08, section 1; STA-10): start a run, park it while it waits and resume it on an
/// answer, suspend and resume it, cancel it, report its status and its events, and forget it. A host never interprets a step: it advances the
/// run with <see cref="IRunStepper"/>, and the engine never knows which host drives it. Every member names the tenant, and a run of another
/// tenant is, to a host, a run that does not exist (TEN-3).</summary>
public interface IRunHost
{
    /// <summary>What the host is: its identifier, whether it is durable, and its capabilities.</summary>
    RunHostDescriptor Descriptor { get; }

    /// <summary>Starts a run. The run's identifier is the idempotency key: a second start with the same run changes nothing.</summary>
    /// <param name="request">The run to start.</param>
    /// <param name="ct">Cancels the start; not the run.</param>
    /// <returns>Whether the start was a duplicate, and the host's reference to the run.</returns>
    ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct);

    /// <summary>Answers a request of a parked run, which resumes when every request of its step has an answer. A second answer to the same
    /// request changes nothing.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the answer is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c> for a run the tenant does not have; <c>run.not_waiting</c> for a run that does
    /// not wait for this request.</exception>
    ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct);

    /// <summary>Cancels a run: the step in flight observes it, and the run ends with <see cref="Runs.RunEndReason.Cancelled"/>.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the cancellation is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>.</exception>
    ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);

    /// <summary>An operator's pause: the step in flight finishes, and the run starts no other until it is resumed.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the suspension is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.already_ended</c>.</exception>
    ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);

    /// <summary>Ends a suspension: the run advances its next step.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the run is resumed.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.not_suspended</c>.</exception>
    ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct);

    /// <summary>The run's status as the host, its authority, knows it (ADR-018), with what it waits for.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The state, or null for a run the tenant does not have, or that the host no longer holds.</returns>
    ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct);

    /// <summary>Reads the run's events after a sequence, in order; with <paramref name="follow"/>, goes on with the events that follow until the
    /// run ends. Stored events come with their gap-free sequence; text deltas are delivered live only, with the sequence 0.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="afterSequence">The last sequence the reader has; 0 for every event.</param>
    /// <param name="follow">Whether to go on with the events that follow.</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events; none for a run the tenant does not have.</returns>
    IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, CancellationToken ct);

    /// <summary>Removes what the host holds of a run (MEM-6).</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when nothing of the run is held.</returns>
    ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct);

    /// <summary>Removes what the host holds of a tenant that is being deleted (TEN-8).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when nothing of the tenant is held.</returns>
    ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct);
}
