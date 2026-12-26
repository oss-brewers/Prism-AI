using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>A passage a caller was given and may cite later: its tenant, dataset, document and chunk (L08, section 7).</summary>
/// <param name="Tenant">The tenant the passage was read in.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">Its document.</param>
/// <param name="ChunkId">Its chunk.</param>
public sealed record PassageRef(WorkspaceId Tenant, DatasetId Dataset, DocumentId Document, string ChunkId);

/// <summary>
/// Signed, expiring handles of passages (L08, section 7; C1.6), in place of a run's in-memory citation registry: a host
/// gives the handle with a passage and sends it back to cite or re-read it. A handle that is forged, expired, or of
/// another tenant is refused.
/// </summary>
public interface IPassageRefs
{
    /// <summary>A handle of the passage, valid for the lifetime given, or the default (24 hours).</summary>
    /// <param name="passage">The passage.</param>
    /// <param name="lifetime">How long the handle is valid.</param>
    string Issue(PassageRef passage, TimeSpan? lifetime = null);

    /// <summary>The passage a handle names, when it is genuine, unexpired and of the current tenant.</summary>
    /// <param name="handle">The handle.</param>
    Result<PassageRef> Resolve(string? handle);
}

/// <summary>The codes of refused passage handles.</summary>
public static class PassageRefErrors
{
    /// <summary>The handle is not one Prism-RAG issued, or it has expired.</summary>
    public const string Invalid = "passage.ref_invalid";

    /// <summary>The handle was issued in another tenant.</summary>
    public const string Foreign = "passage.ref_foreign";
}
