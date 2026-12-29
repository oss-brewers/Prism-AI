namespace Prism.Studio.Planes;

/// <summary>How a context binding reaches Prism-RAG (L06, section 1; L02, section 5).</summary>
public enum ContextBindingMode
{
    /// <summary>In this process, where the host has the role <c>context</c>: Prism-RAG's request pipeline is called with no socket.</summary>
    InProcess,

    /// <summary>At an address of the operator's allow-list, with a service token for the audience <c>prism-rag</c>.</summary>
    Http,
}

/// <summary>What the last check of a binding found (<c>POST /context-bindings/{slug}:check</c>).</summary>
public enum ContextBindingState
{
    /// <summary>Not checked yet.</summary>
    Unchecked,

    /// <summary>Prism-RAG answered at a version this Studio supports.</summary>
    Ready,

    /// <summary>Prism-RAG did not answer.</summary>
    Unreachable,

    /// <summary>Prism-RAG answered at a version this Studio was not tested against, or the binding's mode is not offered by this host.</summary>
    Unsupported,
}

/// <summary>A workspace's connection to Prism-RAG, by its slug (L02, section 5: <c>context_bindings</c>). The credential is a secret's name, never a
/// value: it is read at the moment of each call.</summary>
/// <param name="Slug">The binding's slug, unique in the workspace.</param>
/// <param name="Name">Its name for people.</param>
/// <param name="Mode">How it reaches Prism-RAG.</param>
public sealed record ContextBinding(string Slug, string Name, ContextBindingMode Mode)
{
    /// <summary>The address of Prism-RAG, for <see cref="ContextBindingMode.Http"/>.</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>The name of the workspace's secret that holds the binding's credential, for <see cref="ContextBindingMode.Http"/>.</summary>
    public string? CredentialSecret { get; init; }

    /// <summary>The API version Prism-RAG reported at the last check.</summary>
    public string? ApiVersion { get; init; }

    /// <summary>What the last check found.</summary>
    public ContextBindingState State { get; init; } = ContextBindingState.Unchecked;

    /// <summary>When it was last checked.</summary>
    public DateTimeOffset? CheckedAt { get; init; }
}

/// <summary>Reads a workspace's context bindings (L02, section 5). The context plane, the saga of a workspace's life and the capabilities read them
/// through this; only the Catalogue module writes them.</summary>
public interface IContextBindingSource
{
    /// <summary>The workspace's bindings, by slug.</summary>
    ValueTask<IReadOnlyList<ContextBinding>> ListAsync(WorkspaceId workspace, CancellationToken ct);

    /// <summary>One binding of the workspace, or null when it has none of that slug.</summary>
    ValueTask<ContextBinding?> FindAsync(WorkspaceId workspace, string slug, CancellationToken ct);
}
