using PrismRag.Abstractions.Models;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// What the model-backed query steps were answered (design document 06, section 3): kept for ten minutes by the model,
/// the prompt and its input, so that a question asked again, or paged, makes no second call.
/// </summary>
internal sealed class QueryModelCache(TimeProvider clock)
{
    /// <summary>How long an answer is kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The most answers kept.</summary>
    public const int Capacity = 10_000;

    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, JsonElement Answer)> _answers = new(StringComparer.Ordinal);

    public int Count => _answers.Count;

    public async Task<JsonElement?> GetAsync(string model, string prompt, Func<CancellationToken, Task<JsonElement?>> ask, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{prompt}")));
        var now = clock.GetUtcNow();
        if (_answers.TryGetValue(key, out var known) && known.Until > now)
        {
            return known.Answer;
        }

        var answer = await ask(cancellationToken).ConfigureAwait(false);
        if (answer is { } found)
        {
            if (_answers.Count >= Capacity)
            {
                foreach (var stale in _answers.OrderBy(entry => entry.Value.Until).Take(Math.Max(1, _answers.Count - Capacity + 1)).Select(entry => entry.Key).ToList())
                {
                    _answers.TryRemove(stale, out _);
                }
            }

            _answers[key] = (now + Lifetime, found);
        }

        return answer;
    }
}

/// <summary>
/// The structured-output calls of the query steps: the step's chat model (the request's <c>queryModel</c>, or the
/// workspace's default), asked for a JSON object, its answer read from a code fence or a sentence, and cached.
/// </summary>
internal sealed class QueryModelCalls(IModelResolver models, QueryModelCache cache)
{
    /// <summary>The prefix of the features the gateway meters the query steps under.</summary>
    public const string FeaturePrefix = "retrieval.";

    /// <summary>The model feature of a query step (C1.2): the rewrite, the metadata filter, the translation into SQL, and expansion for the others.</summary>
    public static string StepFeature(string step) => step switch
    {
        "rewrite" => ModelFeatures.RetrievalRewrite,
        "metadata-filter" => ModelFeatures.RetrievalFilter,
        Sql.SqlAnswerService.Step => ModelFeatures.RetrievalSql,
        _ => ModelFeatures.RetrievalExpand,
    };

    /// <summary>The JSON object the step's model answers the prompt with, or null when it gives none.</summary>
    /// <exception cref="ModelUnavailableException">No chat model can be used.</exception>
    public async Task<JsonElement?> AskAsync(string step, RetrievalSettings settings, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string? model = settings.QueryModel is { Length: > 0 } text && ModelTarget.IsValid(text) ? text : null;
        return await cache.GetAsync(model?.ToString() ?? "default", prompt, async token =>
        {
            var chat = await models.ChatAsync(new ModelUse(StepFeature(step)), model, token).ConfigureAwait(false);
            var response = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], new ChatOptions { ResponseFormat = ChatResponseFormat.Json, Temperature = 0 }, token).ConfigureAwait(false);
            return Parse(response.Text);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The JSON object in a model's answer, or null.</summary>
    public static JsonElement? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}', StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether a failure of a model call is one the step passes over, noting it.</summary>
    public static bool IsSkippable(Exception exception) => exception is ModelUnavailableException or PortException or HttpRequestException or JsonException or InvalidOperationException or TimeoutException;
}

/// <summary>
/// Step 200 (design document 06, section 3; FR-RET-010): with <c>multiTurn</c> and a history, a follow-up question is
/// rewritten with the last six turns into one that stands alone, which becomes the working query; a question that stands
/// alone comes back as it was. The original is in the trace; a failure leaves the question as asked.
/// </summary>
internal sealed class MultiTurnRewriteStep(QueryModelCalls calls) : IBuiltInRetrievalStep
{
    /// <summary>The turns of the history the rewrite reads.</summary>
    public const int Turns = 6;

    public string Id => RetrievalSteps.Rewrite;

    public int Order => 200;

    public static string Prompt(IReadOnlyList<RetrievalTurn> history, string question)
    {
        ArgumentNullException.ThrowIfNull(history);
        var turns = string.Join('\n', history.TakeLast(Turns).Select(turn => $"{turn.Role}: {turn.Text.Trim()}"));
        return $$"""
            Rewrite the user's last question so that it can be understood without the conversation before it: replace pronouns and references with what they refer to, in the language of the question. If it already stands alone, give it back unchanged.
            Answer with only a JSON object such as {"question": "..."}.

            Conversation:
            {{turns}}

            Last question:
            {{question}}
            """;
    }

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Settings.MultiTurn)
        {
            if (run.Request.History is not { Count: > 0 } history)
            {
                run.Note("Multi-turn rewriting was skipped: the question has no conversation before it.");
            }
            else
            {
                try
                {
                    var answer = await calls.AskAsync("rewrite", run.Settings, Prompt(history, context.Query), cancellationToken).ConfigureAwait(false);
                    var rewritten = answer is { } found && found.TryGetProperty("question", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : null;
                    if (string.IsNullOrEmpty(rewritten))
                    {
                        run.Note("Multi-turn rewriting was skipped: the model gave no question.");
                    }
                    else if (!string.Equals(rewritten, context.Query.Trim(), StringComparison.Ordinal))
                    {
                        run.Note($"The question \"{context.Query}\" was rewritten from the conversation as \"{rewritten}\".");
                        context.Query = rewritten;
                    }
                    else
                    {
                        run.Note("The question stands alone and was not rewritten.");
                    }
                }
                catch (Exception exception) when (QueryModelCalls.IsSkippable(exception))
                {
                    run.Note($"Multi-turn rewriting failed ({exception.Message}); the question was searched as asked.");
                }
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A translation of the query, searched beside it (design document 06, section 3).</summary>
/// <param name="Language">The language tag.</param>
/// <param name="Text">The translated query.</param>
internal sealed record QueryVariant(string Language, string Text);

/// <summary>
/// Step 300 (design document 06, section 3; FR-RET-012): keyword analysis (up to eight key terms of the question, which
/// the keyword leg adds) and cross-language expansion (the question translated into each language asked for, each a
/// variant the keyword leg searches beside it), at once. Either that fails is skipped, with a note.
/// </summary>
internal sealed class ExpansionStep(QueryModelCalls calls) : IBuiltInRetrievalStep
{
    /// <summary>The most key terms kept.</summary>
    public const int MaximumTerms = 8;

    public string Id => RetrievalSteps.Expansion;

    public int Order => 300;

    public static string KeywordPrompt(string question) => $$"""
        List up to {{MaximumTerms}} key terms and phrases of the question below that a search should match: names, terms and their usual synonyms, in the language of the question.
        Answer with only a JSON object such as {"terms": ["first", "second"]}.

        Question:
        {{question}}
        """;

    public static string TranslationPrompt(string question, IReadOnlyList<string> languages) => $$"""
        Translate the question below into each of these languages: {{string.Join(", ", languages)}}. Keep names and numbers as they are.
        Answer with only a JSON object that maps each language tag to the translation, such as {"{{languages[0]}}": "..."}.

        Question:
        {{question}}
        """;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var keywords = run.Settings.KeywordAnalysis ? KeywordsAsync(run, context.Query, cancellationToken) : Task.CompletedTask;
        var languages = run.Settings.CrossLanguages is { Count: > 0 } wanted ? TranslateAsync(run, context.Query, wanted, cancellationToken) : Task.CompletedTask;
        await Task.WhenAll(keywords, languages).ConfigureAwait(false);
        await next(context, cancellationToken).ConfigureAwait(false);
    }

    private async Task KeywordsAsync(RetrievalRun run, string question, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await calls.AskAsync("keywords", run.Settings, KeywordPrompt(question), cancellationToken).ConfigureAwait(false);
            List<string> terms = answer is { } found && found.TryGetProperty("terms", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim()).Where(term => term.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumTerms)]
                : [];
            run.KeyTerms = terms;
            run.Note(terms.Count > 0 ? $"Keyword analysis added {string.Join(", ", terms)}." : "Keyword analysis was skipped: the model gave no terms.");
        }
        catch (Exception exception) when (QueryModelCalls.IsSkippable(exception))
        {
            run.Note($"Keyword analysis failed ({exception.Message}) and was skipped.");
        }
    }

    private async Task TranslateAsync(RetrievalRun run, string question, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await calls.AskAsync("translate", run.Settings, TranslationPrompt(question, languages), cancellationToken).ConfigureAwait(false);
            List<QueryVariant> variants = answer is { } found
                ? [.. languages.Where(language => found.TryGetProperty(language, out var text) && text.ValueKind == JsonValueKind.String && text.GetString()!.Trim().Length > 0).Select(language => new QueryVariant(language, found.GetProperty(language).GetString()!.Trim()))]
                : [];
            run.Variants = variants;
            run.Note(variants.Count > 0 ? $"The question was also searched in {string.Join(", ", variants.Select(variant => variant.Language))}." : "Cross-language expansion was skipped: the model gave no translation.");
        }
        catch (Exception exception) when (QueryModelCalls.IsSkippable(exception))
        {
            run.Note($"Cross-language expansion failed ({exception.Message}) and was skipped.");
        }
    }
}

/// <summary>
/// Metadata conditions as the portable filter (design document 06, section 4): each condition on the field
/// <c>metadata.&lt;key&gt;</c>, its value read as the field's type (text, number, date, boolean, list), dates compared as
/// ISO 8601 text; the conditions joined by <c>and</c> or <c>or</c>. A field the datasets do not have, an operator its
/// type does not take, or a value that is not of its type is refused.
/// </summary>
internal static class MetadataConditionTranslator
{
    /// <summary>The filter of the conditions, or the problems of those that cannot be one.</summary>
    public static (Filter? Filter, IReadOnlyList<string> Problems) Translate(IReadOnlyList<MetadataCondition> conditions, string logic, IReadOnlyList<MetadataFieldDefinition> fields)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(fields);
        var filters = new List<Filter>();
        var problems = new List<string>();
        foreach (var condition in conditions)
        {
            var field = fields.FirstOrDefault(candidate => string.Equals(candidate.Name, condition.Key, StringComparison.Ordinal));
            if (field is null)
            {
                problems.Add($"The datasets have no metadata field {condition.Key}.");
                continue;
            }

            if (One(condition, field) is { } filter)
            {
                filters.Add(filter);
            }
            else
            {
                problems.Add($"{condition.Key} {condition.Operator} is not a condition a {field.Type} field takes with that value.");
            }
        }

        return problems.Count > 0 || filters.Count == 0
            ? (null, problems)
            : (filters.Count == 1 ? filters[0] : logic == "or" ? Filter.Or([.. filters]) : Filter.And([.. filters]), problems);
    }

    /// <summary>The field of a metadata key in the index.</summary>
    public static string FieldOf(string key) => $"{IndexFields.Metadata}.{key}";

    private static Filter? One(MetadataCondition condition, MetadataFieldDefinition field)
    {
        var name = FieldOf(field.Name);
        var type = field.Type;
        switch (condition.Operator)
        {
            case "is empty":
                return Filter.Not(Filter.Exists(name));
            case "is not empty":
                return Filter.Exists(name);
            case "in" or "not in":
                if (condition.Value is not { ValueKind: JsonValueKind.Array } items)
                {
                    return null;
                }

                List<FilterValue?> values = [.. items.EnumerateArray().Select(item => Value(item, type))];
                if (values.Count == 0 || values.Any(value => value is null))
                {
                    return null;
                }

                var within = Filter.In(name, [.. values.Select(value => value!.Value)]);
                return condition.Operator == "in" ? within : Filter.Not(within);
        }

        if (condition.Value is not { } given || Value(given, type) is not { } typed)
        {
            return null;
        }

        return condition.Operator switch
        {
            "=" => Filter.Eq(name, typed),
            "≠" => Filter.Not(Filter.Eq(name, typed)),
            "contains" when type is "text" or "list" => type == "list" ? Filter.Eq(name, typed) : Filter.Contains(name, (string)typed.Value!),
            "not contains" when type is "text" or "list" => Filter.Not(type == "list" ? Filter.Eq(name, typed) : Filter.Contains(name, (string)typed.Value!)),
            "starts with" when type == "text" => Filter.StartsWith(name, (string)typed.Value!),
            "ends with" when type == "text" => Filter.EndsWith(name, (string)typed.Value!),
            ">" when type is "number" or "date" => Filter.Range(name, typed, null, includeFrom: false),
            "≥" when type is "number" or "date" => Filter.Range(name, typed, null, includeFrom: true),
            "<" when type is "number" or "date" => Filter.Range(name, null, typed, includeTo: false),
            "≤" when type is "number" or "date" => Filter.Range(name, null, typed, includeTo: true),
            _ => null,
        };
    }

    // A value as the field's type: a number, a date as yyyy-MM-dd, a Boolean, or a text (also each item of a list); null
    // when it is not one. Each arm says null as a FilterValue?, as a bare null would become a FilterValue of the null text.
    private static FilterValue? Value(JsonElement value, string type)
    {
        FilterValue? none = null;
        switch (type)
        {
            case "number":
                if (value.ValueKind == JsonValueKind.Number)
                {
                    return value.GetDouble();
                }

                return value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : none;
            case "date":
                if (value.ValueKind == JsonValueKind.String && DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
                {
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }

                return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var year) && year is > 0 and < 10_000 ? string.Create(CultureInfo.InvariantCulture, $"{year:D4}-01-01") : none;
            case "boolean":
                return value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => none };
            default:
                return value.ValueKind switch
                {
                    JsonValueKind.String when value.GetString()!.Length > 0 => value.GetString()!,
                    JsonValueKind.Number => value.GetRawText(),
                    _ => none,
                };
        }
    }
}

/// <summary>
/// A filter evaluated on a record in memory, for a store that cannot filter in its query: the same meaning as the store's,
/// a list field matching when one of its items does, numbers compared as numbers and the rest as text.
/// </summary>
internal static class FilterEvaluator
{
    public static bool Matches(Filter filter, IndexRecord record)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(record);
        return filter switch
        {
            AndFilter and => and.Operands.All(operand => Matches(operand, record)),
            OrFilter or => or.Operands.Any(operand => Matches(operand, record)),
            NotFilter not => !Matches(not.Operand, record),
            EqualsFilter equals => Values(record, equals.Field).Any(value => Compare(value, equals.Value) == 0),
            InFilter within => Values(record, within.Field).Any(value => within.Values.Any(candidate => Compare(value, candidate) == 0)),
            RangeFilter range => Values(record, range.Field).Any(value =>
                (range.From is not { } from || (Compare(value, from) is var low && low != null && (range.IncludeFrom ? low >= 0 : low > 0)))
                && (range.To is not { } to || (Compare(value, to) is var high && high != null && (range.IncludeTo ? high <= 0 : high < 0)))),
            ContainsFilter contains => Values(record, contains.Field).Any(value => Text(value)?.Contains(contains.Text, StringComparison.OrdinalIgnoreCase) == true),
            StartsWithFilter starts => Values(record, starts.Field).Any(value => Text(value)?.StartsWith(starts.Text, StringComparison.OrdinalIgnoreCase) == true),
            EndsWithFilter ends => Values(record, ends.Field).Any(value => Text(value)?.EndsWith(ends.Text, StringComparison.OrdinalIgnoreCase) == true),
            ExistsFilter exists => Values(record, exists.Field).Any(value => value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)),
            _ => true,
        };
    }

    // The values of a field of the record: a metadata key's, each item of a list on its own.
    private static IEnumerable<JsonElement> Values(IndexRecord record, string field)
    {
        JsonElement? value;
        if (field is IndexFields.DatasetId or IndexFields.DocumentId or IndexFields.WorkspaceId)
        {
            // The scope fields are the record's own, not among its fields.
            var scope = field == IndexFields.DatasetId ? record.Dataset.ToString() : field == IndexFields.WorkspaceId ? record.Workspace.ToString() : record.Document?.ToString();
            return scope is null ? [] : [JsonSerializer.SerializeToElement(scope)];
        }

        if (field.StartsWith(IndexFields.Metadata + ".", StringComparison.Ordinal))
        {
            var metadata = RecordFields.Json(record.Fields.GetValueOrDefault(IndexFields.Metadata));
            value = metadata is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty(field[(IndexFields.Metadata.Length + 1)..], out var item) ? item : null;
        }
        else
        {
            value = RecordFields.Json(record.Fields.GetValueOrDefault(field));
        }

        return value switch
        {
            null => [],
            { ValueKind: JsonValueKind.Array } list => list.EnumerateArray(),
            { } single => [single],
        };
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    // The order of a record's value against a filter's: numbers as numbers, the rest as text; null when they do not compare.
    private static int? Compare(JsonElement value, FilterValue against) => against.Kind switch
    {
        FilterValueKind.Integer or FilterValueKind.Number when value.ValueKind == JsonValueKind.Number => value.GetDouble().CompareTo(Convert.ToDouble(against.Value, CultureInfo.InvariantCulture)),
        FilterValueKind.Integer or FilterValueKind.Number when value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number.CompareTo(Convert.ToDouble(against.Value, CultureInfo.InvariantCulture)),
        FilterValueKind.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean().CompareTo((bool)against.Value!),
        FilterValueKind.String when Text(value) is { } text => string.Compare(text, (string)against.Value!, StringComparison.OrdinalIgnoreCase),
        _ => null,
    };
}

/// <summary>
/// Step 400 (design document 06, section 4; FR-RET-013): the metadata filter. Manual conditions are checked against the
/// datasets' metadata fields and a wrong one refuses the retrieval; the automatic modes ask the model for conditions over
/// the field catalogue (every field, or the semi-automatic mode's own), and an answer that does not check out means no
/// filter. The filter goes to the store where it filters in its query, and is applied to the candidates otherwise.
/// </summary>
internal sealed class MetadataFilterStep(QueryModelCalls calls, ISearchIndexProvider search) : IBuiltInRetrievalStep
{
    /// <summary>The most values of a field the catalogue lists for the model.</summary>
    public const int CatalogueValues = 20;

    public string Id => RetrievalSteps.MetadataFilter;

    public int Order => 400;

    /// <summary>The metadata fields of the datasets searched, each name once.</summary>
    public static IReadOnlyList<MetadataFieldDefinition> Fields(IReadOnlyList<SearchableDataset> datasets)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        return [.. datasets.SelectMany(dataset => dataset.MetadataFields).GroupBy(field => field.Name, StringComparer.Ordinal).Select(group => group.First())];
    }

    public static string Prompt(string question, IReadOnlyList<MetadataFieldDefinition> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var catalogue = new JsonArray([.. fields.Select(field => (JsonNode?)new JsonObject
        {
            ["key"] = field.Name,
            ["type"] = field.Type,
            ["description"] = field.Description ?? string.Empty,
            ["values"] = new JsonArray([.. (field.Values ?? []).Take(CatalogueValues).Select(value => (JsonNode?)JsonValue.Create(value))]),
        })]);
        return $$"""
            Find the conditions on the documents' metadata that the question below asks for, such as a year, an author or a department, using only these fields:
            {{catalogue.ToJsonString()}}
            The operators are: {{string.Join(", ", MetadataCondition.Operators)}}. Dates are written yyyy-MM-dd. Give no condition the question does not ask for.
            Answer with only a JSON object such as {"logic": "and", "conditions": [{"key": "year", "operator": "≥", "value": 2024}]}, with no conditions when there are none.

            Question:
            {{question}}
            """;
    }

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Settings.MetadataFilter is not { } settings)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        var fields = Fields(run.Datasets);
        Filter? filter;
        if (settings.Mode == "manual")
        {
            var (manual, problems) = MetadataConditionTranslator.Translate(settings.Conditions ?? [], settings.Logic, fields);
            if (manual is null)
            {
                run.Error = Error.Validation(RetrievalErrors.Invalid, $"metadataFilter: {string.Join(" ", problems)}");
                return;
            }

            filter = manual;
        }
        else
        {
            filter = await AutomaticAsync(run, context.Query, settings.Mode == "semi" ? [.. fields.Where(field => settings.Fields!.Contains(field.Name, StringComparer.Ordinal))] : fields, cancellationToken).ConfigureAwait(false);
        }

        if (filter is not null)
        {
            if (search.Capabilities.HasFlag(SearchCapabilities.FilterPushdown))
            {
                context.Filter = context.Filter is { } scope ? Filter.And(scope, filter) : filter;
                run.Note("The metadata filter was applied in the store.");
            }
            else
            {
                run.PostFilter = run.PostFilter is { } access ? Filter.And(access, filter) : filter;
                run.Note("The store cannot filter by metadata in its query; the filter was applied to the candidates.");
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Filter?> AutomaticAsync(RetrievalRun run, string question, IReadOnlyList<MetadataFieldDefinition> fields, CancellationToken cancellationToken)
    {
        if (fields.Count == 0)
        {
            run.Note("The metadata filter was skipped: the datasets have no metadata fields to filter on.");
            return null;
        }

        try
        {
            var answer = await calls.AskAsync("metadata-filter", run.Settings, Prompt(question, fields), cancellationToken).ConfigureAwait(false);
            if (answer is not { } found || !found.TryGetProperty("conditions", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                run.Note("The metadata filter was skipped: the model gave no conditions.");
                return null;
            }

            var conditions = list.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String && item.TryGetProperty("operator", out var op) && op.ValueKind == JsonValueKind.String)
                .Select(item => new MetadataCondition(item.GetProperty("key").GetString()!, item.GetProperty("operator").GetString()!, item.TryGetProperty("value", out var value) ? value.Clone() : null))
                .ToList();
            if (conditions.Count == 0)
            {
                run.Note("The question asks for no metadata condition.");
                return null;
            }

            var logic = found.TryGetProperty("logic", out var given) && given.ValueKind == JsonValueKind.String && given.GetString() == "or" ? "or" : "and";
            var (filter, problems) = MetadataConditionTranslator.Translate(conditions, logic, fields);
            if (filter is null)
            {
                run.Note($"The metadata filter was skipped: the model's conditions do not check out ({string.Join(" ", problems)}).");
                return null;
            }

            run.Note($"The model filtered on {string.Join($" {logic} ", conditions.Select(condition => $"{condition.Key} {condition.Operator} {condition.Value?.GetRawText()}"))}.");
            return filter;
        }
        catch (Exception exception) when (QueryModelCalls.IsSkippable(exception))
        {
            run.Note($"The metadata filter failed ({exception.Message}) and was skipped.");
            return null;
        }
    }
}

/// <summary>
/// Step 1000 (design document 06, section 10; FR-RET-014): with <c>expandParents</c>, each child chunk found is replaced by
/// its parent, read by id; several children of one parent become one result with the highest relevance, and the parent
/// result keeps the children's texts as its matched spans. A parent that cannot be read leaves its children as they are.
/// </summary>
internal sealed class ParentExpansionStep(ISearchIndexProvider search) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.Expand;

    public int Order => 1000;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Settings.ExpandParents && run.Page is { Count: > 0 } page && page.Any(IsChild))
        {
            var parentIds = page.Where(IsChild).Select(ParentOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var index = search.GetIndex(run.Collection);
            var parents = await Task.WhenAll(parentIds.Select(id => index.GetAsync(context.Scope!, id, FieldSelection.All, cancellationToken))).ConfigureAwait(false);
            var byId = parents.OfType<IndexRecord>().ToDictionary(record => record.Id, StringComparer.Ordinal);
            run.Page = Expand(page, byId);
            run.Note($"{page.Count(IsChild)} child chunk{(page.Count(IsChild) == 1 ? string.Empty : "s")} became {byId.Count} parent{(byId.Count == 1 ? string.Empty : "s")}.");
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The page with each child replaced by its parent, once, at the place and with the relevance of its best child.</summary>
    public static IReadOnlyList<RankedRecord> Expand(IReadOnlyList<RankedRecord> page, IReadOnlyDictionary<string, IndexRecord> parents)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(parents);
        var result = new List<RankedRecord>();
        var placed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var ranked in page)
        {
            if (!IsChild(ranked) || ParentOf(ranked) is not { } parentId || !parents.TryGetValue(parentId, out var parent))
            {
                result.Add(ranked);
                continue;
            }

            var span = RecordFields.Text(ranked.Record.Fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty;
            if (placed.TryGetValue(parentId, out var at))
            {
                result[at] = result[at] with { MatchedSpans = [.. result[at].MatchedSpans, span] };
                continue;
            }

            placed[parentId] = result.Count;
            result.Add(ranked with { Record = parent, MatchedSpans = [span] });
        }

        return result;
    }

    private static bool IsChild(RankedRecord ranked) => RecordFields.Text(ranked.Record.Fields.GetValueOrDefault(IndexFields.Kind)) == "child";

    private static string? ParentOf(RankedRecord ranked) => RecordFields.Text(ranked.Record.Fields.GetValueOrDefault(IndexFields.ParentId));
}
