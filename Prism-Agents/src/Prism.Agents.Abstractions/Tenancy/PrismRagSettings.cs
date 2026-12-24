using Prism.Agents.Internal;

namespace Prism.Agents.Tenancy;

/// <summary>A tenant's connection to its Prism-RAG (design 07, section 6.2; CTX-4): the address, the workspace on the other side, a reference to
/// the tenant's API key, and the tenant's own limits on retrieval. Read by the Prism-RAG connection, <c>PrismAI.Agents.PrismRag</c>, for each
/// run; a tenant without an address has no knowledge tools and no retrieval. Equal by value.</summary>
public sealed record PrismRagSettings
{
    private readonly IReadOnlyList<string>? _datasets;

    /// <summary>The address of the tenant's Prism-RAG, such as <c>https://rag.example.com</c>. It passes the outbound guard (SEC-11). No
    /// connection when null.</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>The workspace the requests act in (<c>X-Workspace-Id</c>); the tenant's identifier when null, since in the suite a tenant is a
    /// Prism-RAG workspace.</summary>
    public string? Workspace { get; init; }

    /// <summary>A reference to the tenant's Prism-RAG API key, which the secret provider resolves in the tenant's scope when a client is made; the
    /// service identity. None when null: retrieval then runs only as a user.</summary>
    public string? Credential { get; init; }

    /// <summary>Whether a run with no user may retrieve under the tenant's API key, where its agent allows it too. Default: false.</summary>
    public bool AllowServiceIdentity { get; init; }

    /// <summary>The datasets the tenant's agents may search, narrowing every agent's own list; each agent's list when null (CTX-6).</summary>
    public IReadOnlyList<string>? Datasets { get => _datasets; init => _datasets = value is null ? null : Frozen.List(value); }

    /// <summary>The time a call may take; the agent's when null.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <inheritdoc />
    public bool Equals(PrismRagSettings? other) =>
        other is not null && Equals(Endpoint, other.Endpoint) && string.Equals(Workspace, other.Workspace, StringComparison.Ordinal)
        && string.Equals(Credential, other.Credential, StringComparison.Ordinal) && AllowServiceIdentity == other.AllowServiceIdentity && Timeout == other.Timeout
        && (Datasets is null ? other.Datasets is null : other.Datasets is not null && Datasets.SequenceEqual(other.Datasets, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Endpoint, Workspace, Credential, AllowServiceIdentity);
}
