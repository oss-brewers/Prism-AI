using Prism.Agents.Runs;

namespace Prism.Agents.Storage;

/// <summary>The status of a run as the run host reports it, projected onto the run record (design 02, section 3; ADR-018). A projection only
/// moves forward: one with a sequence not above the record's is ignored, and a terminal status is never left.</summary>
public sealed record RunProjection
{
    /// <summary>The status.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>The host's sequence of the change.</summary>
    public required long Sequence { get; init; }

    /// <summary>When the change happened.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>How the run ended, for a terminal status that no step commit recorded.</summary>
    public RunEnd? End { get; init; }
}
