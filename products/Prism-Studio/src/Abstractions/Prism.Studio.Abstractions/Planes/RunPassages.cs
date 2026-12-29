namespace Prism.Studio.Planes;

/// <summary>The passages a run's knowledge retrieved, by the number the run cited each under (T10.5): what the end of a turn needs to have Prism-RAG
/// attribute the answer's statements, and no passage's text. The runtime pack writes them as its knowledge retrieves; the apps part reads them when
/// the run ends.</summary>
public interface IRunPassages
{
    /// <summary>Records passages of a run; a number already recorded keeps what was recorded first.</summary>
    ValueTask AddAsync(WorkspaceId workspace, RunId run, IReadOnlyList<RunPassage> passages, CancellationToken ct);

    /// <summary>The passages of a run, in order of number; none for a run that retrieved nothing.</summary>
    ValueTask<IReadOnlyList<RunPassage>> ListAsync(WorkspaceId workspace, RunId run, CancellationToken ct);
}

/// <summary>A passage a run retrieved.</summary>
/// <param name="Number">The number the run's answer cites it under.</param>
/// <param name="Binding">The context binding it was retrieved from.</param>
/// <param name="Chunk">The chunk it is.</param>
public sealed record RunPassage(int Number, string Binding, string Chunk)
{
    /// <summary>Prism-RAG's signed handle of the passage, which a citation names it by; null when Prism-RAG gave none.</summary>
    public string? Ref { get; init; }
}
