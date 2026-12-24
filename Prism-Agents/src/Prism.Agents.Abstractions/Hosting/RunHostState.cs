using Prism.Agents.Runs;

namespace Prism.Agents.Hosting;

/// <summary>A run's state as its host knows it (design 08, section 1): the host is the authority for the status, and the run record is its
/// projection (ADR-018).</summary>
/// <param name="Run">The run.</param>
/// <param name="Status">The status.</param>
/// <param name="StatusAt">When the status was entered.</param>
/// <param name="HostReference">The host's reference to the run.</param>
/// <param name="LastSequence">The sequence of the last stored event.</param>
/// <param name="Pending">What the run waits for, while it is parked.</param>
public sealed record RunHostState(RunId Run, RunStatus Status, DateTimeOffset StatusAt, string HostReference, long LastSequence, IReadOnlyList<PendingRequest> Pending);
