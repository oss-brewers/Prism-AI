namespace Prism.Studio.Artefacts;

/// <summary>What an artefact is: an agent plan or a flow plan (L01, section 6).</summary>
public enum ArtefactKind
{
    /// <summary>An agent plan, supplied to Prism-Agents.</summary>
    Agent,

    /// <summary>A flow plan, supplied to Prism AI Workflow.</summary>
    Workflow,
}

/// <summary>An artefact's key within a workspace.</summary>
public sealed record ArtefactRef(ArtefactKind Kind, string Name, string Version);

/// <summary>A published plan: immutable, keyed by workspace, kind, name and version, and identified by its content's hash.</summary>
public sealed record PublishedArtefact(WorkspaceId Workspace, ArtefactRef Ref)
{
    /// <summary>The plan's schema, such as <c>prism.studio/agent/1</c>.</summary>
    public required string Schema { get; init; }

    /// <summary>The canonical JSON, UTF-8.</summary>
    public required ReadOnlyMemory<byte> Content { get; init; }

    /// <summary>The SHA-256 of the content, lower-case hexadecimal.</summary>
    public required string ContentHash { get; init; }

    /// <summary>The design version it belongs to; null for a test artefact.</summary>
    public DesignVersionId? DesignVersion { get; init; }

    /// <summary>When a test artefact may be swept.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>The runtime's side of the hand-over (L05, section 2): reads artefacts by exact reference. It never calls the design part.</summary>
public interface IPublishedArtifactReader
{
    /// <summary>The artefact, or null when the workspace has none under that reference.</summary>
    ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct);

    /// <summary>The single agent artefact stored under a pinned name (L05, section 3.3), or null for any other name or for none.</summary>
    ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct);

    /// <summary>A blob by its hash, or null when the workspace has none.</summary>
    ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct);
}

/// <summary>The publication's side of the hand-over.</summary>
public interface IPublishedArtifactWriter
{
    /// <summary>Adds an artefact. False when it existed already with the same content.</summary>
    /// <exception cref="ArtefactCollisionException">The key exists with other content: a defect, never a race.</exception>
    ValueTask<bool> AddAsync(PublishedArtefact artefact, CancellationToken ct);
}

/// <summary>An artefact's key exists with content of another hash (L04, section 7: <c>studio.publish.artefact_collision</c>).</summary>
public sealed class ArtefactCollisionException(ArtefactRef reference, string storedHash, string newHash)
    : Exception($"The artefact {reference.Kind} {reference.Name} {reference.Version} exists with content {storedHash}, not {newHash}.")
{
    /// <summary>The key.</summary>
    public ArtefactRef Reference { get; } = reference;
}

/// <summary>The artefact store could not be reached. A component treats it as "try later", never as "not found" (L05, section 2).</summary>
public sealed class ArtefactStoreUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
