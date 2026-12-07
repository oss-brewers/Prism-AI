using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The lexical leg as a query of the service's full Lucene syntax: each term in each field it searches, weighted by the
/// term's weight times the field's boost; each phrase in quotes with its slop; the share of terms a record must match as
/// a required clause of every combination of that many terms. Raw text, when there is nothing else, is escaped and
/// analysed by the service, and any word matches.
/// </summary>
internal static class AzureLexicalQuery
{
    /// <summary>The most combinations a minimum share of terms is written as.</summary>
    public const int MaximumCombinations = 256;

    /// <summary>The query text and the fields it searches, or null when the query has nothing to search for.</summary>
    /// <exception cref="PermanentPortException">The minimum share of terms needs more combinations than the plugin writes.</exception>
    public static (string Search, IReadOnlyList<string> Fields)? Build(LexicalQuery query, AzureSearchLayout layout)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(layout);
        IReadOnlyList<FieldBoost> fields = query.Fields.Count > 0
            ? [.. query.Fields.Where(field => layout.Find(field.Field) is { Type: FieldType.Text or FieldType.Keyword })]
            : [.. layout.TextFields.Select(field => new FieldBoost(field))];
        if (fields.Count == 0)
        {
            return null;
        }

        var searched = fields.Select(field => field.Field).Distinct(StringComparer.Ordinal).ToList();
        var terms = query.Terms.Where(term => !string.IsNullOrWhiteSpace(term.Text) && term.Weight > 0).ToList();
        var phrases = query.Phrases.Where(phrase => phrase.Terms.Count > 0 && phrase.Weight > 0).ToList();
        if (terms.Count == 0 && phrases.Count == 0)
        {
            return string.IsNullOrWhiteSpace(query.RawText) ? null : (Escape(query.RawText), searched);
        }

        var clauses = new List<string>();
        foreach (var term in terms)
        {
            foreach (var field in fields)
            {
                clauses.Add($"{field.Field}:{Escape(term.Text)}^{Boost(term.Weight * field.Boost)}");
            }
        }

        foreach (var phrase in phrases)
        {
            var text = string.Join(' ', phrase.Terms.Select(Escape));
            foreach (var field in fields)
            {
                var slop = phrase.Slop > 0 ? $"~{phrase.Slop.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
                clauses.Add($"{field.Field}:\"{text}\"{slop}^{Boost(phrase.Weight * field.Boost)}");
            }
        }

        var required = (int)Math.Ceiling((query.MinimumShouldMatch * terms.Count) - 1e-9);
        if (required > 1)
        {
            clauses.Insert(0, $"+({Required(terms, fields, Math.Min(required, terms.Count))})");
        }

        return (string.Join(' ', clauses), searched);
    }

    /// <summary>Text as literal words of the Lucene syntax: every operator character escaped.</summary>
    public static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if ("+-&|!(){}[]^\"~*?:\\/".Contains(character, StringComparison.Ordinal))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }

    private static string Boost(double weight) => Math.Max(weight, 1e-6).ToString("0.######", CultureInfo.InvariantCulture);

    // Every combination of the given number of terms, each term in any of the fields: a record must match one combination.
    private static string Required(List<WeightedTerm> terms, IReadOnlyList<FieldBoost> fields, int count)
    {
        var combinations = new List<string>();
        void Choose(int start, List<int> chosen)
        {
            if (combinations.Count > MaximumCombinations)
            {
                throw new PermanentPortException($"A lexical query of {terms.Count} terms that must match {count} of them is more than Azure AI Search is asked for; lower the share of terms.");
            }

            if (chosen.Count == count)
            {
                combinations.Add($"({string.Join(" AND ", chosen.Select(index => AnyField(terms[index].Text, fields)))})");
                return;
            }

            for (var index = start; index <= terms.Count - (count - chosen.Count); index++)
            {
                chosen.Add(index);
                Choose(index + 1, chosen);
                chosen.RemoveAt(chosen.Count - 1);
            }
        }

        Choose(0, []);
        return string.Join(" OR ", combinations);
    }

    private static string AnyField(string term, IReadOnlyList<FieldBoost> fields) =>
        fields.Count == 1 ? $"{fields[0].Field}:{Escape(term)}" : $"({string.Join(" OR ", fields.Select(field => $"{field.Field}:{Escape(term)}"))})";
}
