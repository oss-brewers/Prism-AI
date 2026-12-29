using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>What a retrieval template holds for a retrieval (L04, section 1.4; L08, section 1).</summary>
internal sealed record RetrievalTemplateBody(string Strategy, RetrievalSettings Settings)
{
    /// <summary>The datasets it names, by name or identifier; empty when the request names them.</summary>
    public IReadOnlyList<string> Datasets { get; init; } = [];

    /// <summary>The datasets a strategy may widen to.</summary>
    public IReadOnlyList<string> FallbackDatasets { get; init; } = [];

    /// <summary>The strategy's own section, or an empty object.</summary>
    public JsonElement StrategySettings { get; init; } = JsonElement.Parse("{}");

    /// <summary>The answer section, or null.</summary>
    public JsonElement? Answer { get; init; }

    /// <summary>The functions applied to each passage's text, in order.</summary>
    public IReadOnlyList<string> Postprocess { get; init; } = [];

    /// <summary>The longest a retrieval may take, in seconds, or null for the deployment's.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>The model calls a retrieval may make, or null for the deployment's.</summary>
    public int? ModelCalls { get; init; }

    /// <summary>The tokens a retrieval may spend, or null for the deployment's.</summary>
    public long? Tokens { get; init; }
}

/// <summary>
/// Reading a retrieval template, and narrowing it by a request (L08, section 1.1): a request that names a template may only
/// make the retrieval smaller. A setting of the request equal to its default counts as not given.
/// </summary>
internal static class RetrievalResolution
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The body of a resolved retrieval template's document.</summary>
    public static RetrievalTemplateBody Read(JsonElement document)
    {
        var node = JsonNode.Parse(document.GetRawText()) as JsonObject ?? [];
        var strategy = Text(node["strategy"]) ?? "hybrid";
        var settings = node["settings"] is JsonObject section ? section.Deserialize<RetrievalSettings>(_json) ?? RetrievalSettings.Default : RetrievalSettings.Default;
        var limits = node["limits"] as JsonObject;
        return new RetrievalTemplateBody(strategy, settings)
        {
            Datasets = Texts(node["datasets"]),
            FallbackDatasets = Texts(node["fallbackDatasets"]),
            StrategySettings = node[strategy] is JsonObject own ? JsonSerializer.SerializeToElement(own) : JsonElement.Parse("{}"),
            Answer = node["answer"] is JsonObject answer ? JsonSerializer.SerializeToElement(answer) : null,
            Postprocess = Texts(node["postprocess"]),
            TimeoutSeconds = Number(limits?["timeoutSeconds"]) is { } timeout ? (int)timeout : null,
            ModelCalls = Number(limits?["modelCalls"]) is { } calls ? (int)calls : null,
            Tokens = Number(limits?["tokens"]),
        };
    }

    /// <summary>
    /// The template's settings narrowed by the request's (L08, section 1.1), or the first setting the request widens,
    /// as <c>retrieval.template_widened</c> with the setting named.
    /// </summary>
    public static Result<RetrievalSettings> Narrow(RetrievalSettings template, RetrievalSettings? request)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (request is null)
        {
            return template;
        }

        var defaults = RetrievalSettings.Default;
        var result = template;
        if (request.TopN != defaults.TopN)
        {
            if (request.TopN > template.TopN)
            {
                return Widened("topN", "may only be lowered");
            }

            result = result with { TopN = request.TopN };
        }

        if (request.RerankCandidates != defaults.RerankCandidates)
        {
            if (request.RerankCandidates > template.RerankCandidates)
            {
                return Widened("rerankCandidates", "may only be lowered");
            }

            result = result with { RerankCandidates = request.RerankCandidates };
        }

        if (!request.SimilarityThreshold.Equals(defaults.SimilarityThreshold))
        {
            if (request.SimilarityThreshold < template.SimilarityThreshold)
            {
                return Widened("similarityThreshold", "may only be raised");
            }

            result = result with { SimilarityThreshold = request.SimilarityThreshold };
        }

        if (request.StructureBudget != defaults.StructureBudget)
        {
            if (request.StructureBudget > template.StructureBudget)
            {
                return Widened("structureBudget", "may only be lowered");
            }

            result = result with { StructureBudget = request.StructureBudget };
        }

        if (request.Kinds is { } kinds)
        {
            if (template.Kinds is { } allowed && kinds.Any(kind => !allowed.Contains(kind, StringComparer.Ordinal)))
            {
                return Widened("kinds", "may only be a subset of the template's");
            }

            result = result with { Kinds = kinds };
        }

        if (request.CrossLanguages is { } languages)
        {
            if (template.CrossLanguages is not { } allowed || languages.Any(language => !allowed.Contains(language, StringComparer.OrdinalIgnoreCase)))
            {
                return Widened("crossLanguages", "may only be a subset of the template's");
            }

            result = result with { CrossLanguages = languages };
        }

        foreach (var (name, asked, offByDefault, allowed, apply) in new (string, bool, bool, bool, Func<RetrievalSettings, bool, RetrievalSettings>)[]
        {
            ("multiTurn", request.MultiTurn, !defaults.MultiTurn, template.MultiTurn, (s, v) => s with { MultiTurn = v }),
            ("keywordAnalysis", request.KeywordAnalysis, !defaults.KeywordAnalysis, template.KeywordAnalysis, (s, v) => s with { KeywordAnalysis = v }),
            ("expandParents", request.ExpandParents, !defaults.ExpandParents, template.ExpandParents, (s, v) => s with { ExpandParents = v }),
            ("expandStructure", request.ExpandStructure, !defaults.ExpandStructure, template.ExpandStructure, (s, v) => s with { ExpandStructure = v }),
            ("expandGraph", request.ExpandGraph, !defaults.ExpandGraph, template.ExpandGraph, (s, v) => s with { ExpandGraph = v }),
            ("highlight", request.Highlight, !defaults.Highlight, template.Highlight, (s, v) => s with { Highlight = v }),
        })
        {
            // A switch the request left at its default is not given; one it turns on must be on in the template.
            if (asked == offByDefault)
            {
                if (asked && !allowed)
                {
                    return Widened(name, "may only be turned off");
                }

                result = apply(result, asked);
            }
        }

        foreach (var (name, asked, defaultValue, kept) in new (string, string?, string?, string?)[]
        {
            ("rerankModel", request.RerankModel, defaults.RerankModel, template.RerankModel),
            ("queryModel", request.QueryModel, defaults.QueryModel, template.QueryModel),
            ("fusion", request.Fusion, defaults.Fusion, template.Fusion),
        })
        {
            if (!string.Equals(asked, defaultValue, StringComparison.Ordinal) && !string.Equals(asked, kept, StringComparison.Ordinal))
            {
                return Widened(name, "is the template's");
            }
        }

        if (!request.KeywordWeight.Equals(defaults.KeywordWeight) && !request.KeywordWeight.Equals(template.KeywordWeight))
        {
            return Widened("keywordWeight", "is the template's");
        }

        if (request.MetadataFilter is { } filter)
        {
            if (template.MetadataFilter is null)
            {
                result = result with { MetadataFilter = filter };
            }
            else if (template.MetadataFilter is { Mode: "manual", Logic: "and" } kept && filter is { Mode: "manual", Logic: "and" })
            {
                result = result with { MetadataFilter = kept with { Conditions = [.. kept.Conditions ?? [], .. filter.Conditions ?? []] } };
            }
            else
            {
                return Widened("metadataFilter", "may only add manual conditions joined by and to the template's manual and-conditions");
            }
        }

        return result;
    }

    private static Error Widened(string setting, string rule) =>
        Error.Validation(StrategyErrorCodes.TemplateWidened, $"{setting} {rule}: a request that names a template may only narrow it.").WithMetadata("setting", setting);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static long? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static List<string> Texts(JsonNode? node) => node is JsonArray list ? [.. list.Select(Text).OfType<string>()] : [];
}
