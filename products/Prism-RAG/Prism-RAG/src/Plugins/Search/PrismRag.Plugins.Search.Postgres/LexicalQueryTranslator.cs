using System.Globalization;
using System.Text;
using NpgsqlTypes;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The lexical leg as SQL. Each term and phrase is analysed with the text-search configuration of the record it is
/// matched against, so a German record is searched with German stems and an English one with English stems. A
/// term's score is the boosted sum over the fields of <c>ts_rank_cd</c>, normalised by the length of the text; a
/// record's score is the weighted sum of its terms' and phrases' scores, and it qualifies when it matches at least
/// the share of terms the query asks for. A prefilter, the query analysed with every configuration, lets the
/// text indexes find the candidates before the exact test runs on them.
/// </summary>
internal sealed class LexicalQueryTranslator
{
    /// <summary>How <c>ts_rank_cd</c> normalises: divided by one plus the logarithm of the text's length.</summary>
    public const int RankNormalisation = 1;

    /// <summary>The most ways a phrase's slop is spread over its gaps before the test is relaxed to a slop per gap.</summary>
    private const int MaximumSpreads = 64;

    private readonly string _alias;
    private readonly List<(string Placeholder, string Weight)> _terms = [];
    private readonly List<(PhraseTerm Phrase, List<string> Placeholders, string Weight)> _phrases = [];
    private readonly List<(string Column, string Boost)> _fields = [];

    private LexicalQueryTranslator(string alias) => _alias = alias;

    /// <summary>How many terms a record must match.</summary>
    public int Required { get; private set; }

    /// <summary>
    /// The leg for a query, or null when it can match nothing: no term or phrase survives, or none of the fields it
    /// searches is a text field of the collection.
    /// </summary>
    public static LexicalQueryTranslator? Translate(LexicalQuery query, CollectionSchema schema, SqlParameters parameters, string alias = "t")
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(parameters);

        var translator = new LexicalQueryTranslator(alias);
        var fields = query.Fields.Count > 0 ? query.Fields : [new FieldBoost(IndexFields.Text)];
        foreach (var field in fields.Where(field => schema.IsText(field.Field)).DistinctBy(field => field.Field, StringComparer.Ordinal))
        {
            translator._fields.Add(($"{alias}.{CollectionSchema.TextColumn(field.Field)}", parameters.Add(field.Boost, NpgsqlDbType.Double)));
        }

        var terms = query.Terms.Where(term => !string.IsNullOrWhiteSpace(term.Text)).ToList();
        if (terms.Count == 0 && query.Phrases.Count == 0 && query.RawText is { } raw)
        {
            terms = [.. Words(raw).Select(word => new WeightedTerm(word))];
        }

        foreach (var term in terms)
        {
            translator._terms.Add((parameters.Text(term.Text), parameters.Add(term.Weight, NpgsqlDbType.Double)));
        }

        foreach (var phrase in query.Phrases.Where(phrase => phrase.Terms.Any(term => !string.IsNullOrWhiteSpace(term))))
        {
            var words = phrase.Terms.Where(term => !string.IsNullOrWhiteSpace(term)).ToList();
            translator._phrases.Add((phrase with { Terms = words }, [.. words.Select(parameters.Text)], parameters.Add(phrase.Weight, NpgsqlDbType.Double)));
        }

        if (translator._fields.Count == 0 || (translator._terms.Count == 0 && translator._phrases.Count == 0))
        {
            return null;
        }

        translator.Required = terms.Count == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(query.MinimumShouldMatch * terms.Count));
        return translator;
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

    /// <summary>
    /// The query analysed with every configuration, ORed: a record that matches no lexeme of it matches nothing, and
    /// the text indexes find the ones that do. Each analysed form is in it once, a subquery that the CTE <c>lexq</c>
    /// evaluates once: most configurations analyse a word alike, and ORed as they came, sixteen terms made a query of
    /// nearly five hundred branches that every record's match evaluated (WP-9.9). A form that analysed to nothing, a
    /// stop word, is left out.
    /// </summary>
    public string UnionQuery()
    {
        var placeholders = _terms.Select(term => term.Placeholder).Concat(_phrases.SelectMany(phrase => phrase.Placeholders)).Distinct(StringComparer.Ordinal).ToList();
        var analysed = string.Join(", ", TextSearchConfigResolver.Configurations.SelectMany(configuration =>
            placeholders.Select(placeholder => $"plainto_tsquery('{configuration}'::regconfig, {placeholder})")));
        return $"SELECT coalesce(string_agg(DISTINCT '(' || q::text || ')', ' | '), '')::tsquery FROM unnest(ARRAY[{analysed}]) AS q WHERE numnode(q) > 0";
    }

    /// <summary>
    /// The columns of the CTE <c>lexq</c>: the union query <c>u</c>, and each term and phrase analysed once with every
    /// configuration (<c>q{term}_{configuration}</c>, <c>r{phrase}_{configuration}</c>), so that no row analyses a query.
    /// </summary>
    public string QueryColumns()
    {
        var columns = new List<string> { $"({UnionQuery()}) AS u" };
        for (var configuration = 0; configuration < TextSearchConfigResolver.Configurations.Count; configuration++)
        {
            var name = $"'{TextSearchConfigResolver.Configurations[configuration]}'::regconfig";
            for (var index = 0; index < _terms.Count; index++)
            {
                columns.Add(string.Create(CultureInfo.InvariantCulture, $"plainto_tsquery({name}, {_terms[index].Placeholder}) AS q{index}_{configuration}"));
            }

            for (var index = 0; index < _phrases.Count; index++)
            {
                columns.Add(string.Create(CultureInfo.InvariantCulture, $"{PhraseQuery(_phrases[index].Phrase, _phrases[index].Placeholders, name)} AS r{index}_{configuration}"));
            }
        }

        return string.Join(", ", columns);
    }

    /// <summary>True when one of the searched fields matches the union query, which the CTE <c>lexq</c> holds as <c>u</c>.</summary>
    public string Prefilter() => $"({string.Join(" OR ", _fields.Select(field => $"{field.Column} @@ lexq.u"))})";

    /// <summary>
    /// The lateral subqueries that score a record, to be joined after its table: <c>ls.score</c>, <c>ls.matched_terms</c>
    /// and <c>ls.matched_phrases</c>.
    /// </summary>
    public string Scoring()
    {
        var queries = new List<string>();
        for (var index = 0; index < _terms.Count; index++)
        {
            queries.Add($"{ForRecord($"q{index}")} AS q{index}");
        }

        for (var index = 0; index < _phrases.Count; index++)
        {
            queries.Add($"{ForRecord($"r{index}")} AS r{index}");
        }

        var parts = new List<string>();
        for (var index = 0; index < _terms.Count; index++)
        {
            parts.Add($"{Ranked($"lq.q{index}")} AS s{index}");
        }

        for (var index = 0; index < _phrases.Count; index++)
        {
            parts.Add($"{Ranked($"lq.r{index}")} AS h{index}");
        }

        var score = string.Join(" + ", _terms.Select((term, index) => $"{term.Weight} * lr.s{index}").Concat(_phrases.Select((phrase, index) => $"{phrase.Weight} * lr.h{index}")));
        var matchedTerms = _terms.Count == 0 ? "0" : string.Join(" + ", _terms.Select((_, index) => $"(lr.s{index} > 0)::integer"));
        var matchedPhrases = _phrases.Count == 0 ? "0" : string.Join(" + ", _phrases.Select((_, index) => $"(lr.h{index} > 0)::integer"));

        return $"""
            CROSS JOIN LATERAL (SELECT {string.Join(", ", queries)}) AS lq
            CROSS JOIN LATERAL (SELECT {string.Join(", ", parts)}) AS lr
            CROSS JOIN LATERAL (SELECT ({score})::double precision AS score, {matchedTerms} AS matched_terms, {matchedPhrases} AS matched_phrases) AS ls
            """;
    }

    /// <summary>The condition a scored record must meet: enough terms, and at least one term or phrase.</summary>
    public string Qualifies() => string.Create(CultureInfo.InvariantCulture, $"ls.matched_terms >= {Required} AND (ls.matched_terms > 0 OR ls.matched_phrases > 0)");

    /// <summary>The terms of the query, ORed and analysed with the record's configuration, for highlighting.</summary>
    public string HighlightQuery(string alias)
    {
        var placeholders = _terms.Select(term => term.Placeholder).Concat(_phrases.SelectMany(phrase => phrase.Placeholders)).Distinct(StringComparer.Ordinal);
        return $"({string.Join(" || ", placeholders.Select(placeholder => $"plainto_tsquery({alias}.ts_config, {placeholder})"))})";
    }

    /// <summary>The query of <c>lexq</c> analysed with the record's configuration.</summary>
    private string ForRecord(string prefix)
    {
        var cases = TextSearchConfigResolver.Configurations.Select((configuration, index) =>
            string.Create(CultureInfo.InvariantCulture, $"WHEN '{configuration}'::regconfig THEN lexq.{prefix}_{index}"));
        return $"CASE {_alias}.ts_config {string.Join(" ", cases)} ELSE lexq.{prefix}_0 END";
    }

    /// <summary>The boosted sum of the rank of a row query over the searched fields.</summary>
    private string Ranked(string query) =>
        $"({string.Join(" + ", _fields.Select(field => string.Create(CultureInfo.InvariantCulture, $"{field.Boost} * ts_rank_cd({field.Column}, {query}, {RankNormalisation})::double precision")))})";

    /// <summary>
    /// A phrase as a <c>tsquery</c>: its terms in order, the positions between them adding up to at most the slop
    /// more than the phrase's length. Each way of spreading the slop over the gaps is one alternative.
    /// </summary>
    private static string PhraseQuery(PhraseTerm phrase, List<string> placeholders, string configuration)
    {
        var words = placeholders.Select(placeholder => $"plainto_tsquery({configuration}, {placeholder})").ToList();
        if (words.Count == 1)
        {
            return words[0];
        }

        var gaps = words.Count - 1;
        var slop = Math.Max(0, phrase.Slop);
        var spreads = Spreads(gaps, slop).Take(MaximumSpreads + 1).ToList();
        if (spreads.Count > MaximumSpreads)
        {
            // Too many ways for one query: only the spreads that give every gap the same extra positions are tried.
            spreads = [.. Enumerable.Range(0, (slop / gaps) + 1).Select(extra => Enumerable.Repeat(extra, gaps).ToArray())];
        }

        return $"({string.Join(" || ", spreads.Select(spread => Chain(words, spread)))})";
    }

    private static string Chain(List<string> words, int[] extra)
    {
        var query = words[0];
        for (var index = 1; index < words.Count; index++)
        {
            query = string.Create(CultureInfo.InvariantCulture, $"tsquery_phrase({query}, {words[index]}, {1 + extra[index - 1]})");
        }

        return query;
    }

    /// <summary>Every way of giving each of the gaps some extra positions, adding up to at most the slop.</summary>
    private static IEnumerable<int[]> Spreads(int gaps, int slop)
    {
        if (gaps == 0)
        {
            yield return [];
            yield break;
        }

        for (var first = 0; first <= slop; first++)
        {
            foreach (var rest in Spreads(gaps - 1, slop - first))
            {
                yield return [first, .. rest];
            }
        }
    }
}
