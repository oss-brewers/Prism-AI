using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Migration.Export;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Planning;

/// <summary>How one setting of the source was handled.</summary>
internal enum SettingHandling
{
    /// <summary>Carried over to the named Prism-RAG setting.</summary>
    Mapped = 0,

    /// <summary>Known, but the template does not use it; left out without a finding.</summary>
    NotUsedByTemplate = 1,

    /// <summary>Known, with no Prism-RAG equivalent; left out and reported as unmapped when it was in use.</summary>
    NotCarriedOver = 2,

    /// <summary>Not in the mapping table; left out and reported as unmapped.</summary>
    Unknown = 3,
}

/// <summary>What became of one setting of a dataset.</summary>
/// <param name="Setting">The source's setting.</param>
/// <param name="Handling">How it was handled.</param>
/// <param name="Target">The Prism-RAG setting it became, such as <c>chunker.chunkSize</c>, when it was mapped.</param>
internal sealed record SettingResult(string Setting, SettingHandling Handling, string? Target);

/// <summary>
/// The settings mapping table of MAPPING.md, section 5: a dataset's template ("parser" in the source) and its
/// settings to a Prism-RAG template and its parser, chunker, indexer and enrichment settings. Which settings apply
/// depends on the template: the size-based chunking settings only apply to the templates that chunk by size.
/// </summary>
internal static class DatasetSettingsMapping
{
    /// <summary>The source's templates, to Prism-RAG's built-in templates.</summary>
    public static IReadOnlyDictionary<string, string> Templates { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["naive"] = "general",
        ["general"] = "general",
        ["qa"] = "qa",
        ["manual"] = "manual",
        ["table"] = "table",
        ["paper"] = "paper",
        ["book"] = "book",
        ["laws"] = "laws",
        ["presentation"] = "presentation",
        ["picture"] = "picture",
        ["one"] = "one",
        ["audio"] = "audio",
        ["email"] = "email",
    };

    /// <summary>The Prism-RAG templates that chunk by size, and so take the size, overlap, delimiter and child settings.</summary>
    public static IReadOnlySet<string> SizedTemplates { get; } = new HashSet<string>(StringComparer.Ordinal) { "general", "manual", "paper", "book", "laws", "audio", "email" };

    /// <summary>The settings that need a template that chunks by size.</summary>
    public static IReadOnlySet<string> SizedSettings { get; } = new HashSet<string>(StringComparer.Ordinal) { "chunk_token_num", "delimiter", "overlapped_percent", "children_delimiter", "enable_children" };

    /// <summary>The settings known to have no Prism-RAG equivalent, with why.</summary>
    public static IReadOnlyDictionary<string, string> NotCarriedOver { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["layout_recognize"] = "Prism-RAG chooses the parser for each file format; a dataset can name one parser for every file instead.",
        ["html4excel"] = "the Table template reads spreadsheets row by row.",
        ["task_page_size"] = "Prism-RAG sets how a long document is divided into tasks.",
        ["raptor"] = "summary trees are made by a compilation template group in Prism-RAG; set one up for the dataset.",
        ["graphrag"] = "knowledge graphs are made by a compilation template group in Prism-RAG; set one up for the dataset.",
        ["tag_kb_ids"] = "tag sets are set up again in Prism-RAG (the dataset's auto tags, from a tag-source dataset).",
        ["topn_tags"] = "tag sets are set up again in Prism-RAG (the dataset's auto tags, from a tag-source dataset).",
        ["toc_extraction"] = "outlines are made by a compilation template group in Prism-RAG.",
        ["table_context_size"] = "Prism-RAG keeps tables whole with their caption.",
        ["image_context_size"] = "Prism-RAG keeps figures whole with their caption.",
        ["entity_types"] = "knowledge graphs are made by a compilation template group in Prism-RAG.",
    };

    /// <summary>
    /// Maps a dataset: the request that creates it, and the result of each setting. Findings go to the report: unknown
    /// settings and settings in use with no equivalent as unmapped; values that had to change as warnings.
    /// </summary>
    /// <param name="dataset">The source's dataset.</param>
    /// <param name="report">Where findings go.</param>
    /// <param name="results">The result of each setting, for the tests and the plan's details.</param>
    /// <returns>The body of the request that creates the dataset, without its embedding model.</returns>
    public static JsonObject Map(SourceDataset dataset, MigrationReport report, out IReadOnlyList<SettingResult> results)
    {
        var subject = $"{dataset.Name} ({dataset.Id})";
        var outcome = new List<SettingResult>();
        if (!Templates.TryGetValue(dataset.Template, out var template))
        {
            template = "general";
            report.Add(FindingKind.Unmapped, "dataset", subject, $"The template '{dataset.Template}' has no equivalent; the dataset uses the General template.");
        }

        var request = new JsonObject
        {
            ["name"] = dataset.Name,
            ["description"] = dataset.Description,
            ["priority"] = Math.Clamp(dataset.Priority, 0, 100),
        };
        if (dataset.Priority is < 0 or > 100)
        {
            report.Add(FindingKind.Warning, "dataset", subject, string.Create(CultureInfo.InvariantCulture, $"Its rank {dataset.Priority} is outside 0 to 100; its priority is {request["priority"]}."));
        }

        if (dataset.Language is { } language)
        {
            if (SourceMappings.Language(language) is { } tag)
            {
                request["language"] = tag;
            }
            else
            {
                report.Add(FindingKind.Unmapped, "dataset", subject, $"The language '{language}' has no language tag in the mapping; the dataset is English.");
            }
        }

        var sized = SizedTemplates.Contains(template);
        var chunker = new JsonObject { ["chunkSize"] = 512, ["overlapPercent"] = 0, ["delimiters"] = new JsonArray("\n", "。", "！", "？", ".", "!", "?") };
        var chunkerChanged = false;
        var enrichment = new JsonObject();
        var parser = new JsonObject();
        var indexer = new JsonObject { ["filenameWeight"] = 0.1, ["embeddedFields"] = new JsonArray("text") };
        var indexerChanged = false;
        var childrenEnabled = dataset.Settings["enable_children"] is JsonValue enabled && Truthy(enabled);

        foreach (var (key, value) in dataset.Settings.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (SizedSettings.Contains(key) && !sized)
            {
                outcome.Add(new SettingResult(key, SettingHandling.NotUsedByTemplate, null));
                continue;
            }

            switch (key)
            {
                case "chunk_token_num" when Integer(value) is { } size:
                    var clamped = Math.Clamp(size, 64, 8192);
                    if (clamped != size)
                    {
                        report.Add(FindingKind.Warning, "dataset", subject, string.Create(CultureInfo.InvariantCulture, $"Its chunk size of {size} tokens is outside 64 to 8,192; it is {clamped}."));
                    }

                    chunker["chunkSize"] = clamped;
                    chunkerChanged = true;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "chunker.chunkSize"));
                    break;
                case "delimiter" when Text(value) is { Length: > 0 } delimiter:
                    chunker["delimiters"] = new JsonArray([.. Delimiters(delimiter).Select(item => (JsonNode)item)]);
                    chunkerChanged = true;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "chunker.delimiters"));
                    break;
                case "overlapped_percent" when Number(value) is { } overlap:
                    var percent = (int)Math.Round(overlap <= 1 && overlap > 0 ? overlap * 100 : overlap, MidpointRounding.AwayFromZero);
                    var bounded = Math.Clamp(percent, 0, 50);
                    if (bounded != percent)
                    {
                        report.Add(FindingKind.Warning, "dataset", subject, string.Create(CultureInfo.InvariantCulture, $"Its overlap of {percent} % is more than 50 %; it is {bounded} %."));
                    }

                    chunker["overlapPercent"] = bounded;
                    chunkerChanged = true;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "chunker.overlapPercent"));
                    break;
                case "children_delimiter" when childrenEnabled && Text(value) is { Length: > 0 } children:
                    chunker["childDelimiters"] = children.Length > 100 ? children[..100] : children;
                    chunkerChanged = true;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "chunker.childDelimiters"));
                    break;
                case "children_delimiter" or "enable_children":
                    outcome.Add(new SettingResult(key, key == "enable_children" && childrenEnabled ? SettingHandling.Mapped : SettingHandling.NotUsedByTemplate, key == "enable_children" && childrenEnabled ? "chunker.childDelimiters" : null));
                    break;
                case "auto_keywords" when Integer(value) is { } keywords:
                    if (keywords > 0)
                    {
                        enrichment["keywords"] = Math.Clamp(keywords, 0, 30);
                    }

                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "enrichment.keywords"));
                    break;
                case "auto_questions" when Integer(value) is { } questions:
                    if (questions > 0)
                    {
                        enrichment["questions"] = Math.Clamp(questions, 0, 10);
                    }

                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "enrichment.questions"));
                    break;
                case "filename_embd_weight" when Number(value) is { } weight:
                    indexer["filenameWeight"] = Math.Clamp(weight, 0, 1);
                    indexerChanged = true;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "indexer.filenameWeight"));
                    break;
                case "pages" when Pages(value) is var pages:
                    if (pages is { Length: > 0 })
                    {
                        parser["pageRanges"] = pages;
                    }

                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "parser.pageRanges"));
                    break;
                case "layout_recognize" when PlainText(value):
                    parser["ocr"] = false;
                    outcome.Add(new SettingResult(key, SettingHandling.Mapped, "parser.ocr"));
                    break;
                default:
                    if (NotCarriedOver.TryGetValue(key, out var reason))
                    {
                        outcome.Add(new SettingResult(key, SettingHandling.NotCarriedOver, null));
                        if (InUse(key, value))
                        {
                            report.Add(FindingKind.Unmapped, "dataset", subject, $"The setting {key} is not carried over: {reason}");
                        }
                    }
                    else
                    {
                        outcome.Add(new SettingResult(key, SettingHandling.Unknown, null));
                        report.Add(FindingKind.Unmapped, "dataset", subject, $"The setting {key} is not in the mapping and was left out (value {Shorten(value)}).");
                    }

                    break;
            }
        }

        // A dataset is pinned to the built-in template of its method; settings that differ from that template's go in a tenant
        // template that extends it, which the import publishes before it creates the dataset (C7.1).
        var stages = new JsonObject();
        if (parser.Count > 0)
        {
            parser["parser"] = "auto";
            stages["parse"] = parser;
        }

        if (chunkerChanged)
        {
            stages["chunk"] = new JsonObject
            {
                ["chunker"] = template == "general" ? "token" : template,
                ["chunkSize"] = chunker["chunkSize"]!.DeepClone(),
                ["overlapPercent"] = chunker["overlapPercent"]!.DeepClone(),
                ["delimiters"] = string.Concat(chunker["delimiters"]!.AsArray().Select(item => item!.GetValue<string>()).Select(item => item.Length == 1 ? item : $"`{item}`")),
            };
            if (chunker["childDelimiters"] is { } children)
            {
                stages["chunk"]!["childDelimiters"] = children.DeepClone();
            }
        }

        if (enrichment.Count > 0)
        {
            stages["enrich"] = new JsonArray([.. enrichment.Select(item => (JsonNode)new JsonObject { ["enricher"] = item.Key, ["count"] = item.Value!.DeepClone() })]);
        }

        if (indexerChanged)
        {
            stages["embed"] = new JsonObject { ["fields"] = indexer["embeddedFields"]!.DeepClone(), ["filenameWeight"] = indexer["filenameWeight"]!.DeepClone() };
        }

        // A built-in template is always named with its version (L04, section 4).
        var builtIn = "builtin/" + template + "@1";
        if (stages.Count > 0)
        {
            var name = TemplateName(dataset.Id);
            request["ingestionTemplate"] = new JsonObject
            {
                ["template"] = "prism.rag/1.0",
                ["kind"] = "ingestion",
                ["name"] = name,
                ["description"] = $"The settings of the imported dataset {dataset.Name}.",
                ["extends"] = builtIn,
                ["stages"] = stages,
            };
            request["templates"] = new JsonArray(name);
        }
        else
        {
            request["templates"] = new JsonArray(builtIn);
        }

        if (enrichment.Count > 0)
        {
            report.Add(FindingKind.Action, "dataset", subject, "It generates keywords or questions with a chat model: the workspace needs a default chat model before its documents are ingested.");
        }

        if (dataset.SimilarityThreshold is not null || dataset.VectorSimilarityWeight is not null)
        {
            report.Add(FindingKind.Note, "dataset", subject, "Its retrieval threshold and weights are set on the assistants and agents that search it in Prism-RAG; the imported assistants carry their own.");
        }

        results = outcome;
        return request;
    }

    /// <summary>The name of the tenant template that holds an imported dataset's own settings: <c>import-</c> and its source id.</summary>
    public static string TemplateName(string sourceId)
    {
        var id = new string([.. sourceId.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);
        return "import-" + (id.Length == 0 ? "dataset" : id[..Math.Min(id.Length, 50)]);
    }

    /// <summary>
    /// The source's delimiter text as a list: each character on its own, except text between backticks, which is one
    /// delimiter however long.
    /// </summary>
    public static IReadOnlyList<string> Delimiters(string text)
    {
        var delimiters = new List<string>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '`')
            {
                var end = text.IndexOf('`', index + 1, StringComparison.Ordinal);
                if (end > index + 1)
                {
                    delimiters.Add(text[(index + 1)..end]);
                    index = end;
                    continue;
                }
            }

            var single = char.IsSurrogate(text[index]) && index + 1 < text.Length ? text.Substring(index++, 2) : text[index].ToString();
            if (!delimiters.Contains(single, StringComparer.Ordinal))
            {
                delimiters.Add(single);
            }
        }

        return delimiters;
    }

    // The source's page ranges, [[from, to], ...], as "from-to,..."; nothing for every page.
    private static string? Pages(JsonNode? value)
    {
        if (value is not JsonArray ranges)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var range in ranges.OfType<JsonArray>())
        {
            if (range.Count == 2 && Integer(range[0]) is { } from && Integer(range[1]) is { } to)
            {
                if (from <= 1 && to >= 100_000)
                {
                    return null;
                }

                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{Math.Max(from, 1)}-{to}"));
            }
        }

        return parts.Count > 0 ? string.Join(',', parts) : null;
    }

    private static bool PlainText(JsonNode? value) =>
        value is JsonValue item && ((item.TryGetValue<bool>(out var flag) && !flag) || (item.TryGetValue<string>(out var text) && string.Equals(text, "Plain Text", StringComparison.OrdinalIgnoreCase)));

    // A setting with no equivalent matters only when it does something: a feature switched on, a list that is not empty.
    private static bool InUse(string key, JsonNode? value) => key switch
    {
        "raptor" => value is JsonObject raptor && Truthy(raptor["use_raptor"]),
        "graphrag" => value is JsonObject graph && Truthy(graph["use_graphrag"]),
        "layout_recognize" or "html4excel" or "task_page_size" => false,
        _ => value switch
        {
            null => false,
            JsonArray array => array.Count > 0,
            JsonObject json => json.Count > 0,
            JsonValue item when item.TryGetValue<bool>(out var flag) => flag,
            JsonValue item when Number(item) is { } number => number != 0,
            JsonValue item when item.TryGetValue<string>(out var text) => text.Length > 0,
            _ => true,
        },
    };

    private static bool Truthy(JsonNode? value) => value is JsonValue item && ((item.TryGetValue<bool>(out var flag) && flag) || (Number(item) is { } number && number != 0) || (item.TryGetValue<string>(out var text) && text is "true" or "1"));

    private static string? Text(JsonNode? value) => value is JsonValue item && item.TryGetValue<string>(out var text) ? text : null;

    private static double? Number(JsonNode? value) => value is JsonValue item
        ? item.GetValueKind() == JsonValueKind.Number ? item.GetValue<double>()
        : item.TryGetValue<string>(out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        : null;

    private static int? Integer(JsonNode? value) => Number(value) is { } number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    private static string Shorten(JsonNode? value)
    {
        var text = value?.ToJsonString() ?? "null";
        return text.Length > 60 ? new StringBuilder(text, 0, 57, 60).Append("...").ToString() : text;
    }
}
