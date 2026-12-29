using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Workspaces;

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

    /// <summary>A context layer of a solution at its live version (L04, section 8), or, when <paramref name="orLatest"/> is set and it has no live version
    /// (a test), at its latest: missing when there is no such design or it is not a context layer, not permitted when the caller may not read it,
    /// unpublished when it has no such version.</summary>
    ValueTask<Lookup<ContextLayerVersion>> ContextLayerAsync(string solution, string design, bool orLatest, CancellationToken ct);
}

/// <summary>A context layer's version as the resolver reads it: what its <c>artefacts</c> hold, the binding, the templates' identities and the pins.</summary>
/// <param name="Slug">The design's slug.</param>
/// <param name="Number">The version's number.</param>
/// <param name="Artefacts">The version's <c>artefacts</c>, as stored.</param>
public sealed record ContextLayerVersion(string Slug, int Number, string Artefacts);

/// <summary>A design as the publication handles it: where it is, its latest version, and the caller as the design tables record people.</summary>
/// <param name="Id">The design.</param>
/// <param name="Solution">Its solution's slug.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind">Its kind: agent, team, flow or context.</param>
/// <param name="Latest">Its latest version's number; null before the first.</param>
public sealed record DesignHandle(Guid Id, string Solution, string Slug, string Kind, int? Latest)
{
    /// <summary>The caller, as <c>published_by</c> and <c>updated_by</c> hold people.</summary>
    public required Guid Actor { get; init; }

    /// <summary>Its solution's identifier.</summary>
    public Guid SolutionId { get; init; }
}

/// <summary>A design's draft: its document (as 2.0), the hash a client bases its next save on, and its revision.</summary>
/// <param name="Document">The document's JSON.</param>
/// <param name="Hash">Its hash.</param>
/// <param name="Revision">The draft's revision.</param>
public sealed record DraftSnapshot(string Document, string Hash, long Revision);

/// <summary>What the validator found in a document at a stage, and the version of the policy it judged against.</summary>
/// <param name="Findings">The findings, in order.</param>
/// <param name="PolicyVersion">The workspace policy's version.</param>
public sealed record DesignValidation(IReadOnlyList<Finding> Findings, int PolicyVersion);

/// <summary>The drafts of designs, as the publication reads them (T6.5; L04, section 7, steps 1 to 4).</summary>
public interface IDesignDrafts
{
    /// <summary>A design the caller holds a permission on: not found when the caller may not read it, forbidden when they may read and not act.</summary>
    ValueTask<Result<DesignHandle>> FindAsync(string solution, string design, Permission permission, CancellationToken ct);

    /// <summary>The design's draft; null when it has none.</summary>
    ValueTask<DraftSnapshot?> ReadDraftAsync(DesignHandle design, CancellationToken ct);

    /// <summary>Validates a document of the design, passes 1 to 6, at the publish stage or the test stage; the designs of a release count as
    /// published (<c>CNV-509</c>).</summary>
    ValueTask<DesignValidation> ValidateAsync(DesignHandle design, string document, bool forTest, CancellationToken ct, IReadOnlySet<string>? release = null);
}

/// <summary>A design version's entry: what an app whose live version it is runs.</summary>
/// <param name="VersionId">The version.</param>
/// <param name="Entry">Its entry artefact.</param>
public sealed record DesignVersionEntry(Guid VersionId, ArtefactRef Entry);

/// <summary>The versions of designs, as the app runner reads them (T6.5).</summary>
public interface IDesignVersions
{
    /// <summary>A version's entry; null when the design has no such version.</summary>
    ValueTask<DesignVersionEntry?> EntryAsync(WorkspaceId workspace, Guid design, int number, CancellationToken ct);
}
