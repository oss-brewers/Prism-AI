namespace Prism.Studio.Planes;

/// <summary>Who a run acts for when it reads a context layer (T10.5; L07, section 8): the person who started it, or the app it runs in for a visitor,
/// a key, a schedule or a channel, with the datasets an app's principal may read (<c>app_principal_scope</c>). The apps part answers it from the
/// run's link; the runtime pack asks it, since Prism-Agents' run knows its user and not its app.</summary>
public interface IRunIdentities
{
    /// <summary>The run's identity; null for a run Studio did not start.</summary>
    ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct);
}

/// <summary>Who a run acts for.</summary>
/// <param name="Principal">The principal a retrieval is made as: a user without workspace-wide permissions, whose grants Prism-RAG applies, or an
/// app with its permissions.</param>
public sealed record RunIdentity(Principal Principal)
{
    /// <summary>The datasets the principal may read, by Prism-RAG's identifiers; null when Prism-RAG's grants alone decide.</summary>
    public IReadOnlyList<string>? Datasets { get; init; }
}
