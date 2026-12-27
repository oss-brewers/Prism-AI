using Prism.Studio.Artefacts;

namespace Prism.Studio.Design;

/// <summary>A design's version as a document that names it is resolved against (L04, section 8): its number, what it compiled to, and for an
/// agent's entry its plan's bytes, so that a delegate's risk and a pinned copy can be made.</summary>
/// <param name="Slug">The design's slug.</param>
/// <param name="Kind">Its kind: agent, team, flow or context.</param>
/// <param name="Number">The version's number.</param>
public sealed record DesignVersionInfo(string Slug, string Kind, int Number)
{
    /// <summary>What the version compiled to; the first is its entry.</summary>
    public required IReadOnlyList<ArtefactRef> Artefacts { get; init; }

    /// <summary>The entry's plan, canonical bytes, when the entry is an agent.</summary>
    public ReadOnlyMemory<byte>? EntryAgentPlan { get; init; }

    /// <summary>What the design is for.</summary>
    public string? Description { get; init; }
}

/// <summary>Reads the designs of a solution for the resolver (T6.4), as the caller sees them.</summary>
public interface IDesignReader
{
    /// <summary>A design of a solution at its latest version: missing when there is no such design, not permitted when the caller may not read
    /// it, unpublished when it has no version.</summary>
    ValueTask<Lookup<DesignVersionInfo>> LatestAsync(string solution, string design, CancellationToken ct);
}
