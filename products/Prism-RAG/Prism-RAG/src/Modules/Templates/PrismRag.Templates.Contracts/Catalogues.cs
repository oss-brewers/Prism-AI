using System.Text.Json;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Templates.Contracts;

/// <summary>A supporting function as the validator and the catalogue see it (L06, section 1).</summary>
/// <param name="Id">Its identifier, such as <c>dates.normalise</c>.</param>
/// <param name="Version">Its version; a reference names it, so that behaviour does not change under a template.</param>
/// <param name="Description">What it does.</param>
/// <param name="InputSchema">The JSON Schema of its input.</param>
/// <param name="OutputSchema">The JSON Schema of its output.</param>
/// <param name="Callable">Whether a model may call it as a tool: its input schema is one a model can fill.</param>
public sealed record FunctionInfo(string Id, int Version, string Description, JsonElement InputSchema, JsonElement OutputSchema, bool Callable);

/// <summary>The supporting functions of this deployment (C4.5). The default knows none.</summary>
public interface IFunctionCatalogue
{
    /// <summary>Every function, each version.</summary>
    IReadOnlyList<FunctionInfo> Functions { get; }

    /// <summary>A function by identifier and version, or null.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="version">The version.</param>
    FunctionInfo? Find(string id, int version);
}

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
}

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
}

/// <summary>What the host supplies that some templates need (L04, section 5, TPL-405 and TPL-633).</summary>
/// <param name="SkillScripts">Whether a skill script runner is supplied.</param>
/// <param name="AgenticRetriever">Whether an agentic retriever is supplied.</param>
/// <param name="WebSearch">Whether a web search provider is loaded.</param>
public sealed record HostCapabilities(bool SkillScripts, bool AgenticRetriever, bool WebSearch);
