using Prism.Agents.Tenancy;

namespace Prism.Agents.Knowledge;

/// <summary>The source registry of one run, as one step sees it (design 07, section 6.6; CTX-7): it gives each passage that reaches the model a
/// number that is unique in the run, whether a context provider or a tool supplied it, and gives a passage seen before the number it already has.
/// It also remembers the documents the model was shown, which a later call of the run may name (design 07, section 6.5). What it registers is
/// kept in the run's journal, as context items, before the passages reach the model: a step entered again, a resumed run and the run's result
/// read the same numbers. A context provider reaches it as a service of the agent it is handed (<c>context.Agent.GetService</c>); a tool through
/// <see cref="ISourceRegistries"/>.</summary>
public interface ISourceRegistry
{
    /// <summary>The run's tenant.</summary>
    TenantId Tenant { get; }

    /// <summary>The run.</summary>
    RunId Run { get; }

    /// <summary>The step the registry serves.</summary>
    int StepIndex { get; }

    /// <summary>Every passage registered in the run so far, in order of number.</summary>
    IReadOnlyList<SourceReference> Sources { get; }

    /// <summary>Registers passages and documents that are about to reach the model, and returns each passage's number. A passage of a chunk
    /// already registered keeps its number. A registration is keyed by its step and <paramref name="key"/>: a repeat with the same key, such as a
    /// tool call run again after a restart, keeps what the first recorded.</summary>
    /// <param name="origin">What supplies them: a context provider's key or a tool's name.</param>
    /// <param name="key">What makes the registration unique in the step: the provider's key, or the tool call's id.</param>
    /// <param name="passages">The passages, in the order the model is shown them.</param>
    /// <param name="documents">Documents shown without a passage, such as the rows of a listing.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The passages with their numbers, in the order given.</returns>
    ValueTask<IReadOnlyList<SourceReference>> RegisterAsync(string origin, string key, IReadOnlyList<SourcePassage> passages, IReadOnlyList<SourceDocument> documents,
        CancellationToken ct);

    /// <summary>The document as the run was shown it, by a passage or a row; null for a document the run was never shown.</summary>
    /// <param name="document">The document.</param>
    /// <returns>The document and its dataset, or null.</returns>
    SourceDocument? FindDocument(string document);
}

/// <summary>Opens the source registry of a run for a step (design 07, section 6.6). Registered by <c>AddPrismAgents</c>.</summary>
public interface ISourceRegistries
{
    /// <summary>The registry of a run as a step sees it, with what the journal holds of earlier registrations.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stepIndex">The step.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The registry.</returns>
    ValueTask<ISourceRegistry> OpenAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct);

    /// <summary>Every passage that reached the model in a run, in order of number, read from the journal.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The sources; none for a run that registered none.</returns>
    ValueTask<IReadOnlyList<SourceReference>> ReadAsync(TenantId tenant, RunId run, CancellationToken ct);
}
