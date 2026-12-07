using System.Text.Json.Nodes;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// The lexical leg in the engine's own analysis and ranking (BM25): each term is matched in every searched field's
/// analysed copies, each copy analysed in its own language, and a record's score for the term is the sum over its fields
/// times the field's boost, times the term's weight. A record qualifies when it matches the share of terms the query asks
/// for, rounded up; a phrase, within its slop, adds to the score of a record the terms found, or alone selects the
/// records when there are no terms. Raw text, when there is nothing else, is analysed by the engine and any word matches.
/// </summary>
internal static class EngineLexical
{
    /// <summary>The query of the leg, or null when it can match nothing: no term or phrase survives, or no searched field is a text field.</summary>
    public static JsonObject? Query(LexicalQuery query, EngineLayout layout, EngineLanguages languages)
    {
        ArgumentNullException.ThrowIfNull(query);
        var fields = new JsonArray();
        foreach (var field in (query.Fields.Count > 0 ? query.Fields : [new FieldBoost(IndexFields.Text)])
            .Where(field => layout.IsText(field.Field)).DistinctBy(field => field.Field, StringComparer.Ordinal))
        {
            foreach (var language in languages.Keys)
            {
                fields.Add($"{EngineLayout.TextCopy(field.Field, language)}^{field.Boost.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}");
            }
        }

        var terms = query.Terms.Where(term => !string.IsNullOrWhiteSpace(term.Text)).ToList();
        var phrases = query.Phrases.Select(phrase => phrase with { Terms = [.. phrase.Terms.Where(term => !string.IsNullOrWhiteSpace(term))] }).Where(phrase => phrase.Terms.Count > 0).ToList();
        if (fields.Count == 0)
        {
            return null;
        }

        if (terms.Count == 0 && phrases.Count == 0)
        {
            return string.IsNullOrWhiteSpace(query.RawText) ? null : Match(query.RawText, "most_fields", fields, 1.0);
        }

        var phraseClauses = new JsonArray();
        foreach (var phrase in phrases)
        {
            var clause = Match(string.Join(' ', phrase.Terms), "phrase", fields, phrase.Weight);
            ((JsonObject)clause["multi_match"]!)["slop"] = phrase.Slop;
            phraseClauses.Add(clause);
        }

        if (terms.Count == 0)
        {
            return new JsonObject { ["bool"] = new JsonObject { ["should"] = phraseClauses, ["minimum_should_match"] = 1 } };
        }

        var termClauses = new JsonArray();
        foreach (var term in terms)
        {
            termClauses.Add(Match(term.Text, "most_fields", fields, term.Weight));
        }

        var required = Math.Max(1, (int)Math.Ceiling(query.MinimumShouldMatch * terms.Count));
        var matched = new JsonObject { ["bool"] = new JsonObject { ["should"] = termClauses, ["minimum_should_match"] = required } };
        return phraseClauses.Count == 0
            ? matched
            : new JsonObject { ["bool"] = new JsonObject { ["must"] = new JsonArray { matched }, ["should"] = phraseClauses } };
    }

    /// <summary>The highlighting of the fields a spec names, over their analysed copies.</summary>
    public static JsonObject Highlight(HighlightSpec spec, EngineLayout layout)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var fields = new JsonObject();
        foreach (var field in spec.Fields.Where(layout.IsText).Distinct(StringComparer.Ordinal))
        {
            fields[EngineLayout.TextCopy(field, "*")] = new JsonObject();
        }

        return new JsonObject
        {
            ["pre_tags"] = new JsonArray { spec.PreTag },
            ["post_tags"] = new JsonArray { spec.PostTag },
            ["fragment_size"] = spec.FragmentSize,
            ["number_of_fragments"] = spec.MaximumFragments,
            ["fields"] = fields,
        };
    }

    /// <summary>The fragments of a hit by the field they were found in, from the engine's highlights by analysed copy.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Fragments(JsonObject? highlights)
    {
        var fragments = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (copy, value) in highlights ?? [])
        {
            if (EngineLayout.TextFieldOf(copy) is { } field && value is JsonArray list)
            {
                fragments[field] = [.. (fragments.GetValueOrDefault(field) ?? []).Concat(list.Select(item => item!.GetValue<string>()))];
            }
        }

        return fragments;
    }

    private static JsonObject Match(string text, string type, JsonArray fields, double weight) => new()
    {
        ["multi_match"] = new JsonObject
        {
            ["query"] = text,
            ["type"] = type,
            ["fields"] = fields.DeepClone(),
            ["boost"] = weight,
        },
    };
}
