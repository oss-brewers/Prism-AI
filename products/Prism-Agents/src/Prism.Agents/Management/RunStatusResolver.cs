using Prism.Agents.Hosting;
using Prism.Agents.Storage;

namespace Prism.Agents.Management;

/// <summary>The status a caller sees of one run (design 04, section 11; ADR-018): the run host is the authority, and the run record is its
/// projection. The resolver reconciles the two:
/// <list type="bullet">
/// <item>A terminal record stands: a terminal status is never left, and the end is written once. Its projected sequence may be below the host's
/// last sequence (the ender writes the end at the record's projected sequence plus one), which is not a lag.</item>
/// <item>A host that holds the run gives the status and the time it was entered; when they differ from the record's, the projection is
/// stale.</item>
/// <item>A host that does not hold a run that has not ended leaves the record's status, and says so: the host has finished with it, or lost
/// it (design 08, section 2).</item>
/// </list></summary>
internal static class RunStatusResolver
{
    /// <summary>Reconciles a record with its host's state.</summary>
    /// <param name="record">The run record.</param>
    /// <param name="state">The host's state of the run; null when the host does not hold it.</param>
    /// <returns>The resolution.</returns>
    public static RunStatusResolution Resolve(RunRecord record, RunHostState? state)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.IsTerminal)
        {
            return new RunStatusResolution(record, Stale: false, HeldByHost: state is not null, state?.Pending ?? []);
        }

        if (state is null)
        {
            return new RunStatusResolution(record, Stale: false, HeldByHost: false, []);
        }

        var stale = state.Status != record.Status;
        var resolved = stale ? record with { Status = state.Status, StatusAt = state.StatusAt } : record;
        return new RunStatusResolution(resolved, stale, HeldByHost: true, state.Pending);
    }
}

/// <summary>What the resolver found for a run.</summary>
/// <param name="Record">The record with the status the caller sees.</param>
/// <param name="Stale">Whether the record's own status lagged behind the host's.</param>
/// <param name="HeldByHost">Whether the host holds the run.</param>
/// <param name="Pending">What the run waits for, as the host says.</param>
internal sealed record RunStatusResolution(RunRecord Record, bool Stale, bool HeldByHost, IReadOnlyList<PendingRequest> Pending);
