using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>The sparse vector of a record's text and the terms it holds.</summary>
/// <param name="Indices">The index of each term, a hash of its field, its language and its form.</param>
/// <param name="Values">The weight of each term.</param>
internal sealed record LexicalVector(uint[] Indices, float[] Values)
{
    /// <summary>True when the record has no text to search.</summary>
    public bool IsEmpty => Indices.Length == 0;
}

/// <summary>One term of a query as the lexical leg searches it.</summary>
/// <param name="Weight">How much it counts.</param>
/// <param name="Entries">The indices it is searched as, over every field, language and form, with the weight of each.</param>
internal sealed record EncodedTerm(double Weight, IReadOnlyList<(uint Index, float Value)> Entries);

/// <summary>
/// The lexical leg's text analysis (ADR-023). Qdrant does not analyse language, so each text field of a record is
/// analysed here, with the analyser of the record's language, and becomes the entries of one sparse vector: a term
/// of a field in a language is one index, and its weight is its occurrences over one plus the logarithm of the
/// field's length, as the PostgreSQL store ranks (<c>ts_rank_cd</c> with normalisation 1). A query term is analysed
/// once in every language the plugin keeps apart, and each form is searched in the records of its language only,
/// because the language is part of the index.
/// </summary>
internal sealed class LexicalEncoder
{
    /// <summary>The key of the records analysed without stemming: those in no language the plugin keeps apart.</summary>
    public const string Undetermined = "und";

    private readonly ITextAnalyzer[] _analyzers;
    private readonly string[] _languages;

    public LexicalEncoder(IEnumerable<ITextAnalyzer> analyzers, IEnumerable<string> languages)
    {
        ArgumentNullException.ThrowIfNull(analyzers);
        ArgumentNullException.ThrowIfNull(languages);
        _analyzers = [.. analyzers];
        _languages = [.. languages.Select(Primary).Where(language => language.Length > 0).Distinct(StringComparer.Ordinal), Undetermined];
    }

    /// <summary>The languages a query is analysed in: those kept apart, and the undetermined one.</summary>
    public IReadOnlyList<string> Languages => _languages;

    /// <summary>The key a record's language is analysed and indexed under.</summary>
    public string KeyOf(object? language) =>
        language is string text && Primary(text) is { Length: > 0 } primary && Array.IndexOf(_languages, primary) >= 0 ? primary : Undetermined;

    /// <summary>The sparse vector of the text fields of a record, and its distinct term indices.</summary>
    public LexicalVector Encode(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<string> textFields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(textFields);
        var language = KeyOf(fields.GetValueOrDefault(IndexFields.Language));
        var analyzer = AnalyzerFor(language);
        var weights = new Dictionary<uint, float>();
        foreach (var field in textFields)
        {
            foreach (var text in Texts(fields.GetValueOrDefault(field)))
            {
                var tokens = analyzer.Analyze(text, AnalysisMode.Index);
                if (tokens.Count == 0)
                {
                    continue;
                }

                var norm = 1 + Math.Log(tokens.Count);
                foreach (var group in tokens.GroupBy(token => token.Text, StringComparer.Ordinal))
                {
                    var index = Index(field, language, group.Key);
                    weights[index] = weights.GetValueOrDefault(index) + (float)(group.Count() / norm);
                }
            }
        }

        var ordered = weights.OrderBy(pair => pair.Key).ToList();
        return new LexicalVector([.. ordered.Select(pair => pair.Key)], [.. ordered.Select(pair => pair.Value)]);
    }

    /// <summary>A query term over the fields it searches, with their boosts, in every language.</summary>
    public EncodedTerm Term(string text, double weight, IReadOnlyList<FieldBoost> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var entries = new List<(uint, float)>();
        foreach (var language in _languages)
        {
            var forms = Forms(text, language);
            foreach (var form in forms)
            {
                foreach (var field in fields)
                {
                    entries.Add((Index(field.Field, language, form), (float)(weight * field.Boost / forms.Count)));
                }
            }
        }

        return new EncodedTerm(weight, entries);
    }

    /// <summary>
    /// How many of the query terms the record holds in the fields given: the terms of its payload that a condition on them
    /// would match, worked out again from its text.
    /// </summary>
    public int Matched(IndexRecord record, IReadOnlyList<EncodedTerm> terms, IReadOnlyList<FieldBoost> fields)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(fields);
        var held = Encode(record.Fields, [.. fields.Select(field => field.Field)]).Indices.ToHashSet();
        return terms.Count(term => term.Entries.Any(entry => held.Contains(entry.Index)));
    }

    /// <summary>The forms of a query term in a language: the tokens it analyses into, each once.</summary>
    public IReadOnlyList<string> Forms(string text, string language) =>
        [.. AnalyzerFor(language).Analyze(text, AnalysisMode.Index).Select(token => token.Text).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// True when a field of the record holds the phrase: its terms in order, the positions between them adding up to at
    /// most the slop more than the phrase's length, each term in any of its forms in the record's language.
    /// </summary>
    public bool HasPhrase(IndexRecord record, PhraseTerm phrase, IReadOnlyList<FieldBoost> fields)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(fields);
        var language = KeyOf(record.Fields.GetValueOrDefault(IndexFields.Language));
        var analyzer = AnalyzerFor(language);
        var terms = phrase.Terms.Select(term => Forms(term, language).ToHashSet(StringComparer.Ordinal)).Where(forms => forms.Count > 0).ToList();
        if (terms.Count == 0)
        {
            return false;
        }

        foreach (var field in fields)
        {
            foreach (var text in Texts(record.Fields.GetValueOrDefault(field.Field)))
            {
                var tokens = analyzer.Analyze(text, AnalysisMode.Index).Select(token => token.Text).ToList();
                if (Occurs(tokens, terms, Math.Max(0, phrase.Slop)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The words of raw query text: runs of letters and digits, folded to lower case, each once.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character) || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                word.Append(char.ToLowerInvariant(character));
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return [.. words.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The index of a term of a field in a language: 32 bits of FNV-1a over the three.</summary>
    public static uint Index(string field, string language, string term)
    {
        var hash = 2166136261u;
        foreach (var part in new[] { field, language, term })
        {
            foreach (var value in Encoding.UTF8.GetBytes(part))
            {
                hash = (hash ^ value) * 16777619u;
            }

            hash = (hash ^ 0x1F) * 16777619u;
        }

        return hash;
    }

    private static bool Occurs(List<string> tokens, List<HashSet<string>> terms, int slop)
    {
        for (var start = 0; start < tokens.Count; start++)
        {
            if (!terms[0].Contains(tokens[start]) || !Continues(tokens, terms, 1, start, slop))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    // Whether the terms from the given one follow the position given, with no more than the slop left between them.
    private static bool Continues(List<string> tokens, List<HashSet<string>> terms, int term, int position, int slop)
    {
        if (term == terms.Count)
        {
            return true;
        }

        for (var next = position + 1; next < tokens.Count && next - position - 1 <= slop; next++)
        {
            if (terms[term].Contains(tokens[next]) && Continues(tokens, terms, term + 1, next, slop - (next - position - 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> Texts(object? value) => value switch
    {
        string text when text.Length > 0 => [text],
        IEnumerable<string> texts => texts.Where(text => !string.IsNullOrEmpty(text)),
        System.Collections.IEnumerable items and not string => items.OfType<string>().Where(text => text.Length > 0),
        _ => [],
    };

    private static string Primary(string language) => string.Concat(language.Split('-', 2)[0].Trim().Select(char.ToLowerInvariant));

    private ITextAnalyzer AnalyzerFor(string language)
    {
        var chosen = _analyzers.FirstOrDefault(analyzer => analyzer.Descriptor.Languages.Any(served => string.Equals(served, language, StringComparison.OrdinalIgnoreCase)))
            ?? _analyzers.FirstOrDefault(analyzer => analyzer.Descriptor.Languages.Count == 0)
            ?? throw new InvalidOperationException(
                $"No text analyser serves the language '{language}', and none serves every language. Enable the plugin 'analysis.standard'.");
        return chosen.ForLanguage(language);
    }
}
