using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The stages of an ingestion template and a parsing mode, each written as the other (C4.4). The built-in ingestion
/// templates are the parsing modes' defaults written as templates, so a dataset that pins one ingests as its mode did;
/// until C6.6 the stage runner takes its settings in the parsing mode's shape.
/// </summary>
internal static class IngestionTemplateMapping
{
    // The chunkers that take a size, an overlap and delimiters (their options' schemas say so).
    private static readonly HashSet<string> _sized = new(StringComparer.Ordinal) { "token", "title", "manual", "paper", "book", "laws", "audio", "email" };

    /// <summary>The chunker a parsing mode's template uses: the token chunker for <c>general</c>, the template's own otherwise.</summary>
    public static string ChunkerOf(string template) => template == "general" ? "token" : template;

    /// <summary>The parsing mode's template a chunker stands for.</summary>
    public static string TemplateOf(string chunker) => chunker == "token" ? "general" : chunker;

    /// <summary>The <c>stages</c> of an ingestion template that ingests as a parsing mode does.</summary>
    public static JsonObject ToStages(IngestionConfiguration mode)
    {
        ArgumentNullException.ThrowIfNull(mode);
        var parse = new JsonObject { ["parser"] = mode.Parser.ParserId is { Length: > 0 } parser ? parser : "auto" };
        if (mode.Parser.PageRanges is { Length: > 0 } pages)
        {
            parse["pageRanges"] = pages;
        }

        if (mode.Parser.Ocr is { } ocr)
        {
            parse["ocr"] = ocr;
        }

        if (mode.Parser.Vision is { } vision)
        {
            var node = new JsonObject { ["enabled"] = vision.Enabled, ["tables"] = vision.Tables };
            if (vision.Model is { Length: > 0 } model)
            {
                node["model"] = model;
            }

            if (vision.Prompt is { Length: > 0 } prompt)
            {
                node["prompt"] = prompt;
            }

            parse["vision"] = node;
        }

        if (mode.Parser.SpeechModel is { Length: > 0 } speech)
        {
            parse["speechModel"] = speech;
        }

        var chunker = ChunkerOf(mode.Template);
        var chunk = new JsonObject { ["chunker"] = chunker };
        var defaults = IngestionDefaults.For(mode.Template).Chunker;
        var sizedChanged = mode.Chunker.ChunkSize != defaults.ChunkSize || mode.Chunker.OverlapPercent != defaults.OverlapPercent || !mode.Chunker.Delimiters.SequenceEqual(defaults.Delimiters);
        if (_sized.Contains(chunker) || sizedChanged)
        {
            chunk["chunkSize"] = mode.Chunker.ChunkSize;
            chunk["overlapPercent"] = mode.Chunker.OverlapPercent;
            chunk["delimiters"] = WriteDelimiters(mode.Chunker.Delimiters);
        }

        if (mode.Chunker.ChildDelimiters is { Length: > 0 } child)
        {
            chunk["childDelimiters"] = child;
        }

        if (mode.Chunker.ColumnRoles is { Count: > 0 } roles)
        {
            chunk["columnRoles"] = new JsonObject([.. roles.Select(role => KeyValuePair.Create(role.Key, (JsonNode?)JsonValue.Create(role.Value)))]);
        }

        var stages = new JsonObject { ["parse"] = parse, ["chunk"] = chunk };
        if (Enrich(mode.Enrichment) is { Count: > 0 } enrich)
        {
            stages["enrich"] = enrich;
        }

        stages["embed"] = new JsonObject
        {
            ["fields"] = new JsonArray([.. mode.Indexer.EmbeddedFields.Select(field => (JsonNode?)JsonValue.Create(field))]),
            ["filenameWeight"] = mode.Indexer.FilenameWeight,
        };
        stages["index"] = new JsonObject();
        return stages;
    }

    /// <summary>The parsing mode an ingestion template's resolved <c>stages</c> ingest as; defaults for what they leave out.</summary>
    public static IngestionConfiguration FromStages(JsonObject stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        var parse = stages["parse"] as JsonObject ?? [];
        var chunk = stages["chunk"] as JsonObject ?? [];
        var embed = stages["embed"] as JsonObject ?? [];
        var template = TemplateOf(Text(chunk["chunker"]) ?? "token");
        var defaults = IngestionDefaults.For(template);

        VisionSettings? vision = parse["vision"] is JsonObject v
            ? new VisionSettings(Bool(v["enabled"]) ?? false, Text(v["model"]), Text(v["prompt"]), Bool(v["tables"]) ?? false)
            : null;
        var parser = new ParserSettings(Text(parse["pageRanges"]), Bool(parse["ocr"]), vision, Text(parse["speechModel"]),
            Text(parse["parser"]) is { } id && id != "auto" ? id : null);

        var roles = chunk["columnRoles"] is JsonObject columnRoles
            ? columnRoles.Where(pair => Text(pair.Value) is not null).ToDictionary(pair => pair.Key, pair => Text(pair.Value)!, StringComparer.Ordinal)
            : null;
        var chunker = new ChunkerSettings(
            Int(chunk["chunkSize"]) ?? defaults.Chunker.ChunkSize,
            Int(chunk["overlapPercent"]) ?? defaults.Chunker.OverlapPercent,
            Text(chunk["delimiters"]) is { } delimiters ? ReadDelimiters(delimiters) : defaults.Chunker.Delimiters,
            Text(chunk["childDelimiters"]),
            roles);

        var fields = embed["fields"] is JsonArray list ? list.Select(Text).OfType<string>().ToList() : [.. defaults.Indexer.EmbeddedFields];
        var indexer = new IndexerSettings(Double(embed["filenameWeight"]) ?? defaults.Indexer.FilenameWeight, fields);
        return new IngestionConfiguration(template, parser, chunker, indexer, Enrichment(stages["enrich"] as JsonArray));
    }

    /// <summary>A mode with an enrichment that turns nothing on written as none, as a template without <c>enrich</c> reads back.</summary>
    public static IngestionConfiguration Normalise(IngestionConfiguration mode) =>
        mode.Enrichment is { } enrichment && Enrich(enrichment).Count == 0 ? mode with { Enrichment = null } : mode;

    /// <summary>A mode as canonical JSON, for comparing two configurations.</summary>
    public static string Canonical(IngestionConfiguration mode) => TemplateCanonical.Text(JsonSerializer.SerializeToNode(Normalise(mode), _json));

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    // A delimiter of one character is written as itself; a longer one between back-quotes, as the chunkers read them.
    private static string WriteDelimiters(IEnumerable<string> delimiters) =>
        string.Concat(delimiters.Select(delimiter => delimiter.Length == 1 ? delimiter : $"`{delimiter}`"));

    private static List<string> ReadDelimiters(string text)
    {
        var result = new List<string>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '`' && text.AsSpan(index + 1).IndexOf('`') is var offset and >= 0 && index + 1 + offset is var end)
            {
                result.Add(text[(index + 1)..end]);
                index = end;
            }
            else
            {
                result.Add(text[index].ToString());
            }
        }

        return result;
    }

    private static JsonArray Enrich(EnrichmentSettings? enrichment)
    {
        var list = new JsonArray();
        if (enrichment is null)
        {
            return list;
        }

        JsonObject Item(string enricher, string? prompt, string promptName = "prompt")
        {
            var item = new JsonObject { ["enricher"] = enricher };
            if (prompt is { Length: > 0 })
            {
                item[promptName] = prompt;
            }

            return item;
        }

        string? Prompt(string name) => enrichment.Prompts?.GetValueOrDefault(name);

        if (enrichment.Keywords > 0)
        {
            var item = Item("keywords", Prompt("keywords"));
            item["count"] = enrichment.Keywords;
            list.Add(item);
        }

        if (enrichment.Questions > 0)
        {
            var item = Item("questions", Prompt("questions"));
            item["count"] = enrichment.Questions;
            list.Add(item);
        }

        if (enrichment.AutoTags is { } tags)
        {
            var item = Item("tags", Prompt("tags"));
            item["tagSet"] = tags.TagSource.Value.ToString();
            item["count"] = tags.Count;
            list.Add(item);
        }

        if (enrichment.Summary)
        {
            var item = Item("summary", Prompt("summary"));
            if (Prompt("documentSummary") is { Length: > 0 } document)
            {
                item["documentPrompt"] = document;
            }

            list.Add(item);
        }

        if (enrichment.MetadataFields is { Count: > 0 } || enrichment.BuiltInMetadata is { Count: > 0 })
        {
            var item = Item("metadata", Prompt("metadata"));
            item["fields"] = new JsonArray([.. (enrichment.MetadataFields ?? []).Select(field => (JsonNode?)new JsonObject
            {
                ["name"] = field.Name,
                ["type"] = field.Type,
                ["description"] = field.Description ?? string.Empty,
                ["values"] = new JsonArray([.. (field.Values ?? []).Select(value => (JsonNode?)JsonValue.Create(value))]),
            })]);
            item["builtIn"] = new JsonArray([.. (enrichment.BuiltInMetadata ?? []).Select(name => (JsonNode?)JsonValue.Create(name))]);
            list.Add(item);
        }

        foreach (var item in list.OfType<JsonObject>())
        {
            if (enrichment.Model is { Length: > 0 } model)
            {
                item["model"] = model;
            }

            if (enrichment.Required)
            {
                item["required"] = true;
            }
        }

        return list;
    }

    private static EnrichmentSettings? Enrichment(JsonArray? list)
    {
        var items = list?.OfType<JsonObject>().ToList() ?? [];
        if (items.Count == 0)
        {
            return null;
        }

        JsonObject? Of(string enricher) => items.FirstOrDefault(item => Text(item["enricher"]) == enricher);
        var prompts = new Dictionary<string, string>(StringComparer.Ordinal);
        void Prompt(JsonObject? item, string member, string name)
        {
            if (item is not null && Text(item[member]) is { Length: > 0 } text)
            {
                prompts[name] = text;
            }
        }

        var keywords = Of("keywords");
        var questions = Of("questions");
        var tags = Of("tags");
        var summary = Of("summary");
        var metadata = Of("metadata");
        Prompt(keywords, "prompt", "keywords");
        Prompt(questions, "prompt", "questions");
        Prompt(tags, "prompt", "tags");
        Prompt(summary, "prompt", "summary");
        Prompt(summary, "documentPrompt", "documentSummary");
        Prompt(metadata, "prompt", "metadata");
        var fields = metadata?["fields"] is JsonArray definitions
            ? definitions.OfType<JsonObject>().Select(field => new MetadataFieldDefinition(
                Text(field["name"]) ?? string.Empty,
                Text(field["type"]) ?? "text",
                Text(field["description"]) is { Length: > 0 } description ? description : null,
                field["values"] is JsonArray values && values.Count > 0 ? [.. values.Select(Text).OfType<string>()] : null)).ToList()
            : null;
        var builtIn = metadata?["builtIn"] is JsonArray names && names.Count > 0 ? names.Select(Text).OfType<string>().ToList() : null;
        AutoTagSettings? autoTags = tags is not null && Text(tags["tagSet"]) is { } tagSet && Guid.TryParse(tagSet, out var source)
            ? new AutoTagSettings(new DatasetId(source), Int(tags["count"]) ?? 3)
            : null;
        return new EnrichmentSettings(
            Int(keywords?["count"]) ?? 0,
            Int(questions?["count"]) ?? 0,
            summary is not null,
            fields is { Count: > 0 } ? fields : null,
            builtIn,
            prompts.Count > 0 ? prompts : null,
            items.Select(item => Text(item["model"])).FirstOrDefault(model => model is not null),
            items.Any(item => Bool(item["required"]) == true),
            autoTags);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool? Bool(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static int? Int(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static double? Double(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;
}

/// <summary>Whether an ingestion template's <c>match</c> accepts a document (L04, section 1.1).</summary>
internal static partial class TemplateMatch
{
    /// <summary>True for no <c>match</c>; otherwise every part that it has must accept the document.</summary>
    public static bool Accepts(JsonObject? match, string mediaType, string path, IReadOnlyDictionary<string, JsonElement> metadata)
    {
        if (match is null)
        {
            return true;
        }

        if (match["mediaTypes"] is JsonArray types && !types.Select(type => type?.GetValue<string>()).OfType<string>().Any(type => MediaTypeMatches(type, mediaType)))
        {
            return false;
        }

        if (match["path"] is JsonValue glob && glob.TryGetValue<string>(out var pattern) && !Glob(pattern).IsMatch(path))
        {
            return false;
        }

        if (match["metadata"] is JsonObject conditions)
        {
            var all = conditions["all"] as JsonArray;
            var any = conditions["any"] as JsonArray;
            if (all is not null && !all.OfType<JsonObject>().All(condition => Holds(condition, metadata)))
            {
                return false;
            }

            if (any is not null && !any.OfType<JsonObject>().Any(condition => Holds(condition, metadata)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A media type pattern, with <c>*</c> allowed after the slash, against a document's media type.</summary>
    public static bool MediaTypeMatches(string pattern, string mediaType)
    {
        var type = mediaType.Split(';')[0].Trim();
        return pattern.EndsWith("/*", StringComparison.Ordinal)
            ? type.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, type, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A glob over folder paths and names: <c>**</c> crosses folders, <c>*</c> and <c>?</c> do not.</summary>
    public static Regex Glob(string pattern)
    {
        var builder = new StringBuilder("^");
        for (var index = 0; index < pattern.Length; index++)
        {
            var c = pattern[index];
            if (c == '*' && index + 1 < pattern.Length && pattern[index + 1] == '*')
            {
                // "**/" also matches no folder at all.
                if (index + 2 < pattern.Length && pattern[index + 2] == '/')
                {
                    builder.Append("(?:.*/)?");
                    index += 2;
                }
                else
                {
                    builder.Append(".*");
                    index++;
                }
            }
            else if (c == '*')
            {
                builder.Append("[^/]*");
            }
            else if (c == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(c.ToString()));
            }
        }

        return new Regex(builder.Append('$').ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
    }

    private static bool Holds(JsonObject condition, IReadOnlyDictionary<string, JsonElement> metadata)
    {
        var key = condition["key"]?.GetValue<string>() ?? string.Empty;
        var op = condition["operator"]?.GetValue<string>() ?? "=";
        var expected = condition["value"];
        var present = metadata.TryGetValue(key, out var actual) && actual.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        string Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();
        string ExpectedText() => expected is JsonValue value && value.TryGetValue<string>(out var text) ? text : expected?.ToJsonString() ?? string.Empty;
        int Compare() => actual.ValueKind == JsonValueKind.Number && expected is JsonValue number && number.TryGetValue<double>(out var bound)
            ? actual.GetDouble().CompareTo(bound)
            : string.CompareOrdinal(Text(actual), ExpectedText());

        return op switch
        {
            "is empty" => !present || (actual.ValueKind == JsonValueKind.String && actual.GetString()!.Length == 0),
            "is not empty" => present && !(actual.ValueKind == JsonValueKind.String && actual.GetString()!.Length == 0),
            _ when !present => op is "≠" or "not contains" or "not in",
            "=" => string.Equals(Text(actual), ExpectedText(), StringComparison.Ordinal),
            "≠" => !string.Equals(Text(actual), ExpectedText(), StringComparison.Ordinal),
            "contains" => Text(actual).Contains(ExpectedText(), StringComparison.OrdinalIgnoreCase),
            "not contains" => !Text(actual).Contains(ExpectedText(), StringComparison.OrdinalIgnoreCase),
            "starts with" => Text(actual).StartsWith(ExpectedText(), StringComparison.OrdinalIgnoreCase),
            "ends with" => Text(actual).EndsWith(ExpectedText(), StringComparison.OrdinalIgnoreCase),
            "in" => expected is JsonArray options && options.Any(option => (option is JsonValue v && v.TryGetValue<string>(out var s) ? s : option?.ToJsonString()) == Text(actual)),
            "not in" => expected is not JsonArray list || !list.Any(option => (option is JsonValue v && v.TryGetValue<string>(out var s) ? s : option?.ToJsonString()) == Text(actual)),
            ">" => Compare() > 0,
            "≥" => Compare() >= 0,
            "<" => Compare() < 0,
            "≤" => Compare() <= 0,
            _ => false,
        };
    }
}

/// <summary>What a document ingests with: the configuration, and the extraction and compilation templates its template names.</summary>
/// <param name="Mode">The stage settings.</param>
/// <param name="Extractions">The extraction templates, pinned.</param>
/// <param name="Compilation">The compilation template, pinned; null when there is none.</param>
internal sealed record EffectiveIngestion(IngestionConfiguration Mode, IReadOnlyList<string> Extractions, string? Compilation);

/// <summary>What of a document an ingestion template's <c>match</c> reads.</summary>
/// <param name="MediaType">Its media type.</param>
/// <param name="Path">Its folder path and name.</param>
/// <param name="Metadata">Its metadata.</param>
/// <param name="TemplateVersionId">Its own pin, if it has one.</param>
internal sealed record DocumentForMatch(string MediaType, string Path, IReadOnlyDictionary<string, JsonElement> Metadata, Guid? TemplateVersionId)
{
    /// <summary>A document that no pin's <c>match</c> selects, so that it takes the last pin: a dataset's default configuration.</summary>
    public static DocumentForMatch Unmatched { get; } = new(string.Empty, string.Empty, new Dictionary<string, JsonElement>(), null);
}

/// <summary>
/// A dataset's ingestion template pins (L04, section 6; L05, section 1; C4.4): setting them, with the checks of the pin,
/// and the parsing mode a document ingests as, from its own pin, the first of its dataset's pins that matches it, or its
/// dataset's parsing mode when the dataset has no pin.
/// </summary>
internal sealed class DatasetTemplates(KnowledgeDbContext context, ITemplateResolver templates, IModelResolver models, IKnowledgeContext caller, TimeProvider clock, PrismRag.Abstractions.Hosting.IKnowledgeAuthorizer? authorizer = null) : ITemplateDatasets
{
    public static Error DimensionMismatch(string reference, int? template, int? dataset) =>
        Error.Unprocessable(KnowledgeErrors.TemplateDimensionMismatch, $"The template '{reference}' embeds with {template} dimensions; the dataset's vectors have {dataset}.");

    public async Task<Result<DatasetTemplatesResponse>> GetAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var pins = await PinsAsync(dataset, cancellationToken).ConfigureAwait(false);
        var resolved = new List<DatasetTemplatePinDto>();
        foreach (var pin in pins)
        {
            var template = await templates.GetAsync(new TemplateVersionId(pin.TemplateVersionId), cancellationToken).ConfigureAwait(false);
            if (template.IsSuccess)
            {
                resolved.Add(Dto(pin.Position, template.Value));
            }
        }

        return new DatasetTemplatesResponse(resolved, 0);
    }

    /// <summary>Replaces the pins of a dataset by its id.</summary>
    public async Task<Result<int>> PinAsync(DatasetId dataset, IReadOnlyList<string> references, CancellationToken cancellationToken)
    {
        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var set = await SetAsync(dataset, references, cancellationToken).ConfigureAwait(false);
        return set.IsFailure ? set.Error : set.Value.AffectedDocuments;
    }

    /// <summary>Records the profile applied to a dataset and the retrieval template it names (design 04, section 12).</summary>
    public async Task<Result> RecordProfileAsync(DatasetId dataset, string profile, string? retrievalTemplate, CancellationToken cancellationToken)
    {
        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var held = await context.Datasets.Live().FirstOrDefaultAsync(candidate => candidate.Id == dataset, cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");
        }

        var recorded = held.RecordProfile(profile, retrievalTemplate, clock.GetUtcNow());
        if (recorded.IsFailure)
        {
            return recorded;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>The datasets of the tenant with a pin among those given, with their pins in order (an ontology's roll-out).</summary>
    public async Task<IReadOnlyList<DatasetPins>> PinnedWithAsync(IReadOnlyCollection<string> pins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pins);
        var wanted = pins.Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        var datasets = await context.DatasetTemplatePins.AsNoTracking().Where(pin => wanted.Contains(pin.Reference)).Select(pin => pin.DatasetId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var live = await context.Datasets.Live().AsNoTracking().Where(dataset => datasets.Contains(dataset.Id)).Select(dataset => dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.DatasetTemplatePins.AsNoTracking().Where(pin => live.Contains(pin.DatasetId)).OrderBy(pin => pin.Position)
            .Select(pin => new { pin.DatasetId, pin.Reference }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.GroupBy(row => row.DatasetId).OrderBy(group => group.Key.Value).Select(group => new DatasetPins(group.Key, [.. group.Select(row => row.Reference)]))];
    }

    /// <summary>Asks ingestion to ingest again the dataset's documents whose configuration changed.</summary>
    public async Task<Result> RequestReapplyAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        if (await RefusalAsync(dataset, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var held = await context.Datasets.Live().FirstOrDefaultAsync(candidate => candidate.Id == dataset, cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");
        }

        held.AskReapply(clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    // The decision PUT /datasets/{id}/templates takes (Edit on the dataset, with a key's write scope), taken here too for the
    // callers of the contract (a profile applied, an in-process caller; C7.4). Prism-RAG's own work, which has no caller or
    // runs in a system scope, is not refused.
    private async Task<Error?> RefusalAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        if (caller.IsSystem || caller.User is null || authorizer is null)
        {
            return null;
        }

        var held = await context.Datasets.Live().AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == dataset, cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");
        }

        var resource = new ResourceRef(held.TenantId, KnowledgeResources.Dataset, held.Id.ToString(), held.OwnerSubject, held.SharingScope);
        return await authorizer.DecideAsync(Permission.Edit, resource, Endpoints.KnowledgeEndpointModule.WriteScope, cancellationToken).ConfigureAwait(false) switch
        {
            PermissionDecision.Allow => null,
            PermissionDecision.DenyForbidden => Error.Forbidden(PermissionErrorCodes.Forbidden, "Your role, or your key's scope, does not allow this."),
            _ => Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it."),
        };
    }

    public async Task<Result<DatasetTemplatesResponse>> SetAsync(DatasetId id, IReadOnlyList<string> references, CancellationToken cancellationToken)
    {
        var dataset = await context.Datasets.Live().AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        if (dataset is null)
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");
        }

        if (references is not { Count: > 0 })
        {
            return Error.Unprocessable(TemplateErrorCodes.Invalid, "Pin at least one ingestion template; the last takes every document.");
        }

        return await SetAsync(dataset, references, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces a dataset's pins (L04, section 6): each pinned to a version, all ingestion templates, the last without <c>match</c>.</summary>
    public async Task<Result<DatasetTemplatesResponse>> SetAsync(Dataset dataset, IReadOnlyList<string> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(references);
        var resolved = new List<ResolvedTemplate>();
        for (var index = 0; index < references.Count; index++)
        {
            var template = await templates.ResolveAsync(TemplateKind.Ingestion, references[index], forNewPin: true, cancellationToken).ConfigureAwait(false);
            if (template.IsFailure)
            {
                return template.Error.Code == TemplateErrorCodes.Retired
                    ? template.Error
                    : Error.Unprocessable(TemplateErrorCodes.Invalid, $"'{references[index]}' names no published ingestion template that you can read.");
            }

            if (index == references.Count - 1 && template.Value.Document.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object)
            {
                return Error.Unprocessable(TemplateErrorCodes.Invalid, $"The last pin, '{references[index]}', must take every document: it has a match.");
            }

            if (template.Value.Document.TryGetProperty("models", out var targets) && targets.TryGetProperty("embedding", out var embedding) && embedding.GetString() is { } target)
            {
                ModelFacts facts;
                try
                {
                    facts = await models.DescribeAsync(target, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
                }
                catch (ModelUnavailableException exception)
                {
                    return Error.Unprocessable(TemplateErrorCodes.Invalid, $"The template '{references[index]}' embeds with '{target}', which does not resolve: {exception.Message}");
                }

                if (facts.Dimensions != dataset.EmbeddingDimensions)
                {
                    return DimensionMismatch(references[index], facts.Dimensions, dataset.EmbeddingDimensions);
                }
            }

            resolved.Add(template.Value);
        }

        var before = await DocumentsAsync(dataset.Id, cancellationToken).ConfigureAwait(false);
        var oldModes = new List<string>();
        foreach (var document in before)
        {
            oldModes.Add(Fingerprint(await EffectiveAsync(dataset.Id, dataset.Settings, document, cancellationToken).ConfigureAwait(false)));
        }

        var existing = await context.DatasetTemplatePins.Where(pin => pin.DatasetId == dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.DatasetTemplatePins.RemoveRange(existing);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        for (var index = 0; index < resolved.Count; index++)
        {
            var template = resolved[index];
            var reference = $"{template.Name}@sha256:{template.Identity}";
            context.DatasetTemplatePins.Add(DatasetTemplatePin.Create(Guid.CreateVersion7(), caller.Tenant, dataset.Id, index, reference, template.Id.Value, now));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _pins.Remove(dataset.Id);

        var affected = 0;
        for (var index = 0; index < before.Count; index++)
        {
            var effective = await EffectiveAsync(dataset.Id, dataset.Settings, before[index], cancellationToken).ConfigureAwait(false);
            affected += Fingerprint(effective) == oldModes[index] ? 0 : 1;
        }

        return new DatasetTemplatesResponse([.. resolved.Select((template, index) => Dto(index, template))], affected);
    }

    /// <summary>
    /// The configuration a document ingests with (L05, section 1): its own pin, else the first of its dataset's pins whose
    /// <c>match</c> accepts it (the last when none does), with its dataset's settings applied.
    /// </summary>
    public async Task<IngestionConfiguration> EffectiveModeAsync(DatasetId dataset, DatasetSettings settings, DocumentForMatch document, CancellationToken cancellationToken) =>
        (await EffectiveAsync(dataset, settings, document, cancellationToken).ConfigureAwait(false)).Mode;

    /// <summary>The configuration a dataset's documents take when no pin's <c>match</c> selects them: its last pin's.</summary>
    public Task<IngestionConfiguration> DefaultModeAsync(DatasetId dataset, DatasetSettings settings, CancellationToken cancellationToken) =>
        EffectiveModeAsync(dataset, settings, DocumentForMatch.Unmatched, cancellationToken);

    /// <summary>The configuration a document ingests with, and the extraction templates its ingestion template names (C4.7).</summary>
    public async Task<EffectiveIngestion> EffectiveAsync(DatasetId dataset, DatasetSettings settings, DocumentForMatch document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var effective = await TemplateModeAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        return effective with { Mode = WithDataset(effective.Mode, settings) };
    }

    /// <summary>
    /// A configuration with a dataset's settings in place of its template's: its metadata fields, built-in metadata and
    /// tag source apply to every document of the dataset, whichever template ingests it.
    /// </summary>
    internal static IngestionConfiguration WithDataset(IngestionConfiguration mode, DatasetSettings settings)
    {
        if (settings.MetadataFields is null && settings.BuiltInMetadata is null && settings.AutoTags is null)
        {
            return mode;
        }

        var enrichment = mode.Enrichment ?? new EnrichmentSettings();
        return mode with
        {
            Enrichment = enrichment with
            {
                MetadataFields = settings.MetadataFields ?? enrichment.MetadataFields,
                BuiltInMetadata = settings.BuiltInMetadata ?? enrichment.BuiltInMetadata,
                AutoTags = settings.AutoTags ?? enrichment.AutoTags,
            },
        };
    }

    private async Task<EffectiveIngestion> TemplateModeAsync(DatasetId dataset, DocumentForMatch document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.TemplateVersionId is { } own && await templates.GetAsync(new TemplateVersionId(own), cancellationToken).ConfigureAwait(false) is { IsSuccess: true } pinned)
        {
            return Of(pinned.Value);
        }

        var pins = await PinsAsync(dataset, cancellationToken).ConfigureAwait(false);
        ResolvedTemplate? chosen = null;
        foreach (var pin in pins)
        {
            var template = await templates.GetAsync(new TemplateVersionId(pin.TemplateVersionId), cancellationToken).ConfigureAwait(false);
            if (template.IsFailure)
            {
                continue;
            }

            chosen = template.Value;
            var match = JsonNode.Parse(template.Value.Document.GetRawText())?["match"] as JsonObject;
            if (TemplateMatch.Accepts(match, document.MediaType, document.Path, document.Metadata))
            {
                break;
            }
        }

        // A dataset always has a pin; one whose pinned versions cannot all be read ingests with the general method's defaults.
        return chosen is null ? new EffectiveIngestion(IngestionDefaults.For(IngestionDefaults.DefaultTemplate), [], null) : Of(chosen);
    }

    // What decides a document's configuration: its mode and the extractions, as text to compare.
    private static string Fingerprint(EffectiveIngestion effective) =>
        IngestionTemplateMapping.Canonical(effective.Mode) + "|" + string.Join(',', effective.Extractions) + "|" + effective.Compilation;

    private static EffectiveIngestion Of(ResolvedTemplate template) => new(ModeOf(template), ExtractionsOf(template.Document), CompilationOf(template.Document));


    /// <inheritdoc />
    public async Task<TemplateDataset?> FindAsync(string nameOrId, CancellationToken cancellationToken)
    {
        var query = context.Datasets.Live().AsNoTracking();
        var found = DatasetId.TryParse(nameOrId, out var id)
            ? await query.FirstOrDefaultAsync(dataset => dataset.Id == id, cancellationToken).ConfigureAwait(false)
            : await query.FirstOrDefaultAsync(dataset => dataset.NameKey == Dataset.Normalise(nameOrId), cancellationToken).ConfigureAwait(false);
        return found is null ? null : new TemplateDataset(found.Id, found.Name, found.EmbeddingModel, Facts: null);
    }

    private readonly Dictionary<DatasetId, IReadOnlyList<DatasetTemplatePin>> _pins = [];

    private async Task<IReadOnlyList<DatasetTemplatePin>> PinsAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        if (!_pins.TryGetValue(dataset, out var pins))
        {
            pins = await context.DatasetTemplatePins.AsNoTracking().Where(pin => pin.DatasetId == dataset).OrderBy(pin => pin.Position).ToListAsync(cancellationToken).ConfigureAwait(false);
            _pins[dataset] = pins;
        }

        return pins;
    }

    private async Task<List<DocumentForMatch>> DocumentsAsync(DatasetId dataset, CancellationToken cancellationToken) =>
        [.. (await context.Documents.AsNoTracking().Where(document => document.DatasetId == dataset).Select(document => new { document.MediaType, document.Name, document.Metadata, document.TemplateVersionId })
            .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(row => new DocumentForMatch(row.MediaType, row.Name, row.Metadata, row.TemplateVersionId))];

    private static IngestionConfiguration ModeOf(ResolvedTemplate template) => ModeOf(template.Document);

    /// <summary>The parsing mode of a resolved ingestion template's document.</summary>
    internal static IngestionConfiguration ModeOf(JsonElement document) =>
        IngestionTemplateMapping.FromStages(JsonNode.Parse(document.GetRawText())?["stages"] as JsonObject ?? []);

    /// <summary>The compilation template a resolved ingestion template's document names, pinned; null when it names none.</summary>
    internal static string? CompilationOf(JsonElement document) =>
        document.TryGetProperty("stages", out var stages) && stages.TryGetProperty("compile", out var compile) && compile.ValueKind == JsonValueKind.String && compile.GetString() is { Length: > 0 } reference
            ? reference
            : null;

    /// <summary>The extraction templates a resolved ingestion template's document names.</summary>
    internal static IReadOnlyList<string> ExtractionsOf(JsonElement document) =>
        document.TryGetProperty("stages", out var stages) && stages.TryGetProperty("extract", out var extract) && extract.ValueKind == JsonValueKind.Array
            ? [.. extract.EnumerateArray().Where(reference => reference.ValueKind == JsonValueKind.String).Select(reference => reference.GetString()!)]
            : [];

    private static DatasetTemplatePinDto Dto(int position, ResolvedTemplate template) =>
        new(position, template.Name, template.Version, "sha256:" + template.Identity,
            template.Document.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object ? match : null);
}

/// <summary>The parsing mode and extractions of a resolved ingestion template, for a test of it (C4.9).</summary>
internal sealed class IngestionTemplateModes : IIngestionTemplateModes
{
    public (IngestionConfiguration Mode, IReadOnlyList<string> Extractions) Of(JsonElement resolved) =>
        (DatasetTemplates.ModeOf(resolved), DatasetTemplates.ExtractionsOf(resolved));
}
