using System.Text.Json;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Templates.Contracts;

/// <summary>A supporting function as the catalogue lists it (GET /catalog/functions).</summary>
/// <param name="Id">Its identifier, such as <c>dates.normalise</c>.</param>
/// <param name="Version">Its version; a reference names it, as <c>id@version</c>.</param>
/// <param name="Summary">What it does.</param>
/// <param name="InputSchema">The JSON Schema of its input.</param>
/// <param name="OutputSchema">The JSON Schema of its output.</param>
/// <param name="Callable">Whether a model may call it as a tool.</param>
/// <param name="ReadsReferenceData">Whether it reads the tenant's reference data.</param>
/// <param name="Cost"><c>constant</c>, <c>linear</c> or <c>heavy</c>.</param>
public sealed record FunctionCatalogueItem(string Id, int Version, string Summary, JsonElement InputSchema, JsonElement OutputSchema, bool Callable, bool ReadsReferenceData, string Cost);

/// <summary>A resolved skill reference, as the validator needs it (L06, section 3).</summary>
/// <param name="Name">The skill's name.</param>
/// <param name="Version">The version it resolved to: the SHA-256 of its files.</param>
/// <param name="HasScripts">Whether the skill has scripts.</param>
public sealed record SkillInfo(string Name, string Version, bool HasScripts);

/// <summary>The tenant's skills and the built-in ones (C4.6). The default knows none.</summary>
public interface ISkillLibrary
{
    /// <summary>The version a skill reference names, or null.</summary>
    /// <param name="reference">The reference: <c>name</c>, <c>name@label</c> or <c>name@sha256:…</c>.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<SkillInfo?> FindAsync(string reference, CancellationToken cancellationToken);

    /// <summary>The prompt a skill gives within a token budget (L06, section 5.3), or null when the reference names none.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="tokenBudget">The most tokens of instructions and resources.</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    Task<SkillPrompt?> BuildPromptAsync(string reference, int tokenBudget, CancellationToken cancellationToken);

    /// <summary>The tenant's skills and the built-in ones, by a full-text match of name and description (the MCP tool <c>list_skills</c>, C5.7).</summary>
    /// <param name="query">Words of a name or description; null for every skill.</param>
    /// <param name="limit">The most to give.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<SkillListResponse> ListAsync(string? query, int limit, CancellationToken cancellationToken) => Task.FromResult(new SkillListResponse([]));
}

/// <summary>The prompt a skill version gives (L06, section 5.3): its instructions, then the text resources they name that fit.</summary>
/// <param name="Prompt">The prompt.</param>
/// <param name="Name">The skill's name.</param>
/// <param name="Version">The version.</param>
/// <param name="Included">The resources included, in order of first mention.</param>
/// <param name="Omitted">The resources named but left out, each with why.</param>
/// <param name="OverBudget">Whether the instructions alone exceed the budget.</param>
public sealed record SkillPrompt(string Prompt, string Name, string Version, IReadOnlyList<string> Included, IReadOnlyList<string> Omitted, bool OverBudget);

/// <summary>A retrieval strategy as templates see it (L08, section 2).</summary>
/// <param name="Id">Its identifier, such as <c>hybrid</c>.</param>
/// <param name="SectionSchema">The JSON Schema of its own section of a retrieval template, under its identifier.</param>
/// <param name="Requires">What the datasets must have: <c>compiled-graph</c>, <c>communities</c>, <c>row-projection</c>.</param>
/// <param name="Unavailable">Why it cannot run on this host, or null when it can.</param>
public sealed record StrategyInfo(string Id, JsonElement SectionSchema, IReadOnlyList<string> Requires, string? Unavailable);

/// <summary>The retrieval strategies of this host (C5.1). The default lists the seven architectures' strategies by name.</summary>
public interface IStrategyCatalogue
{
    /// <summary>Every registered strategy.</summary>
    IReadOnlyList<StrategyInfo> Strategies { get; }
}

/// <summary>A dataset a retrieval template names, as the validator needs it (L04, section 5, TPL-631 and TPL-632).</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Name">Its name.</param>
/// <param name="EmbeddingModel">Its embedding model, or null.</param>
/// <param name="Facts">What it has, when known: <c>compiled-graph</c>, <c>communities</c>, <c>row-projection</c>; null when not known.</param>
public sealed record TemplateDataset(DatasetId Id, string Name, string? EmbeddingModel, IReadOnlyList<string>? Facts);

/// <summary>
/// Finds the datasets a retrieval template names, by identifier or name, among those the caller may read. The Knowledge
/// module supplies it; without it the dataset checks are skipped.
/// </summary>
public interface ITemplateDatasets
{
    /// <summary>The dataset a name or an identifier names, if the caller may read it.</summary>
    /// <param name="nameOrId">The dataset's name or identifier.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<TemplateDataset?> FindAsync(string nameOrId, CancellationToken cancellationToken);

    /// <summary>
    /// Pins the dataset's ingestion templates, in the order they are tried, as <c>PUT /datasets/{id}/templates</c> does (C5.10,
    /// for a profile applied); answers how many documents' configuration that changes.
    /// </summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="references">The template references.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    Task<SharedKernel.Result<int>> PinAsync(DatasetId dataset, IReadOnlyList<string> references, CancellationToken cancellationToken) =>
        Task.FromResult<SharedKernel.Result<int>>(SharedKernel.Error.NotImplemented("dataset.pinning_unavailable", "This host cannot pin a dataset's templates."));

    /// <summary>
    /// Records on the dataset the RAG profile applied and the retrieval template it names, which a retrieval or an answer over
    /// the dataset then takes when the request names neither a template nor a strategy (design 04, section 12).
    /// </summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="profile">The profile, as applied.</param>
    /// <param name="retrievalTemplate">The retrieval template, or null to keep the dataset's.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    Task<SharedKernel.Result> RecordProfileAsync(DatasetId dataset, string profile, string? retrievalTemplate, CancellationToken cancellationToken) =>
        Task.FromResult<SharedKernel.Result>(SharedKernel.Error.NotImplemented("dataset.pinning_unavailable", "This host cannot record a dataset's profile."));
    /// <summary>The datasets of the tenant with a pin among those given (<c>name@sha256:…</c>), with all their pins in order (an ontology's roll-out).</summary>
    /// <param name="pins">The pinned references looked for.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlyList<DatasetPins>> PinnedWithAsync(IReadOnlyCollection<string> pins, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DatasetPins>>([]);

    /// <summary>
    /// Has the dataset ingest again the documents whose configuration changed, as <c>POST /datasets/{id}/documents:reapply</c>
    /// does, after an ontology's roll-out pinned it again; the work is done by ingestion, after this returns.
    /// </summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<SharedKernel.Result> RequestReapplyAsync(DatasetId dataset, CancellationToken cancellationToken) =>
        Task.FromResult<SharedKernel.Result>(SharedKernel.Error.NotImplemented("dataset.pinning_unavailable", "This host cannot ingest a dataset's documents again."));
}

/// <summary>What the host supplies that some templates need (L04, section 5, TPL-405 and TPL-633).</summary>
/// <param name="SkillScripts">Whether a skill script runner is supplied.</param>
/// <param name="AgenticRetriever">Whether an agentic retriever is supplied.</param>
/// <param name="WebSearch">Whether a web search provider is loaded.</param>
public sealed record HostCapabilities(bool SkillScripts, bool AgenticRetriever, bool WebSearch);
