using System.Globalization;
using System.Text.Json;

namespace Prism.Agents.PrismRag;

/// <summary>What an agent's definition sets of its retrieval from Prism-RAG (design 07, section 6.4; CTX-3, CTX-5, CTX-6, CTX-10). Every
/// option but the last ones is passed to Prism-RAG's retrieval route as it is: Prism-Agents does no retrieval and no ranking of its own. Equal by
/// value.</summary>
public sealed record PrismRagRetrievalOptions
{
    /// <summary>The default instruction that tells the model how to cite the passages it is given.</summary>
    public const string DefaultCitationInstruction =
        "When a sentence of your answer relies on a passage, end the sentence with the passage's number in square brackets, such as [1]. Cite only the numbers given here.";

    private readonly IReadOnlyList<string> _datasets = [];
    private readonly IReadOnlyList<string>? _crossLanguages;

    /// <summary>The datasets the agent may search, by identifier: the provider and the tools search these and no others, and a tenant may narrow
    /// them (CTX-6). At least one.</summary>
    public required IReadOnlyList<string> Datasets { get => _datasets; init => _datasets = Array.AsReadOnly([.. value ?? []]); }

    /// <summary>How many passages Prism-RAG returns, from 1 to 1,024; its default when null.</summary>
    public int? TopN { get; init; }

    /// <summary>The relevance below which Prism-RAG drops a passage, from 0 to 1; its default when null.</summary>
    public double? SimilarityThreshold { get; init; }

    /// <summary>The weight of keyword similarity, from 0 to 1; its default when null.</summary>
    public double? KeywordWeight { get; init; }

    /// <summary>The model that re-ranks the passages, as Prism-RAG names it (<c>model@instance@provider</c>); none when null, which turns
    /// re-ranking off.</summary>
    public string? RerankModel { get; init; }

    /// <summary>A filter on the documents' metadata, in Prism-RAG's form: an array of conditions <c>{ "key", "operator", "value" }</c>, or an
    /// object <c>{ "conditions": [...], "logic": "and" | "or" }</c>. None when null.</summary>
    public JsonElement? MetadataCondition { get; init; }

    /// <summary>The languages the question is also searched in; none when null.</summary>
    public IReadOnlyList<string>? CrossLanguages { get => _crossLanguages; init => _crossLanguages = value is null ? null : Array.AsReadOnly([.. value]); }

    /// <summary>The most tokens of passages the provider gives the model: passages are kept in Prism-RAG's order, and those that do not fit are
    /// dropped. Default: 4,000.</summary>
    public int PassageTokenBudget { get; init; } = 4_000;

    /// <summary>Whether the model is asked to cite the passages by number. Default: true.</summary>
    public bool Cite { get; init; } = true;

    /// <summary>The instruction that tells the model how to cite, placed with the passages (never in the agent's instructions, SEC-3); under
    /// the definition's control. <see cref="DefaultCitationInstruction"/> when null.</summary>
    public string? CitationInstruction { get; init; }

    /// <summary>What a run does when Prism-RAG cannot be had. Default: <see cref="KnowledgeFailure.FailRun"/>.</summary>
    public KnowledgeFailure OnUnavailable { get; init; } = KnowledgeFailure.FailRun;

    /// <summary>The time a call may take. Default: 10 seconds.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Whether a run with no user may retrieve under the tenant's API key, where the tenant allows it too (CTX-5). Default: false. A
    /// run that has a user never falls back to the tenant's key.</summary>
    public bool AllowServiceIdentity { get; init; }

    /// <summary>What is wrong with the options, each with the option and the fix; none when they are valid.</summary>
    /// <param name="prefix">The prefix of the options' names in the messages.</param>
    /// <returns>The problems.</returns>
    public IReadOnlyList<ConfigurationError> Problems(string prefix = "PrismRag:Retrieve")
    {
        var errors = new List<ConfigurationError>();
        void Add(string member, string message, string fix) => errors.Add(new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, $"{prefix}:{member}", message, fix));
        if (Datasets.Count == 0 || Datasets.Any(string.IsNullOrWhiteSpace))
        {
            Add(nameof(Datasets), "No dataset is named, or a name is empty.", "Name at least one dataset the agent may search.");
        }

        if (TopN is { } top && (top < 1 || top > 1_024))
        {
            Add(nameof(TopN), string.Create(CultureInfo.InvariantCulture, $"Prism-RAG returns from 1 to 1,024 passages, not {top}."), "Set it between 1 and 1,024, or leave it unset.");
        }

        foreach (var (name, value) in new[] { (nameof(SimilarityThreshold), SimilarityThreshold), (nameof(KeywordWeight), KeywordWeight) })
        {
            if (value is { } v && (double.IsNaN(v) || v < 0 || v > 1))
            {
                Add(name, string.Create(CultureInfo.InvariantCulture, $"Prism-RAG takes a value from 0 to 1, not {v}."), "Set it between 0 and 1, or leave it unset.");
            }
        }

        if (MetadataCondition is { } condition && PrismRagRequests.ConditionProblem(condition) is { } problem)
        {
            Add(nameof(MetadataCondition), problem, "Give an array of conditions { key, operator, value }, or { conditions, logic }.");
        }

        if (PassageTokenBudget < 1)
        {
            Add(nameof(PassageTokenBudget), "The budget for passages is not positive.", "Set it above zero.");
        }

        if (Timeout <= TimeSpan.Zero)
        {
            Add(nameof(Timeout), "The time a call may take is not positive.", "Set it above zero.");
        }

        return errors;
    }

    /// <inheritdoc />
    public bool Equals(PrismRagRetrievalOptions? other) =>
        other is not null && Datasets.SequenceEqual(other.Datasets, StringComparer.Ordinal) && TopN == other.TopN && SimilarityThreshold == other.SimilarityThreshold
        && KeywordWeight == other.KeywordWeight && string.Equals(RerankModel, other.RerankModel, StringComparison.Ordinal)
        && string.Equals(MetadataCondition?.GetRawText(), other.MetadataCondition?.GetRawText(), StringComparison.Ordinal)
        && (CrossLanguages is null ? other.CrossLanguages is null : other.CrossLanguages is not null && CrossLanguages.SequenceEqual(other.CrossLanguages, StringComparer.Ordinal))
        && PassageTokenBudget == other.PassageTokenBudget && Cite == other.Cite && string.Equals(CitationInstruction, other.CitationInstruction, StringComparison.Ordinal)
        && OnUnavailable == other.OnUnavailable && Timeout == other.Timeout && AllowServiceIdentity == other.AllowServiceIdentity;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Datasets.Count, TopN, PassageTokenBudget, OnUnavailable);
}
