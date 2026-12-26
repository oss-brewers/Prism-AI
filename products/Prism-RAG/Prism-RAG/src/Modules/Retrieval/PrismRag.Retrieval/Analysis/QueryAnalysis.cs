using PrismRag.Abstractions.Operations;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Text;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Analysis;

/// <summary>A term of a query as the analyser found it, before it is weighted.</summary>
/// <param name="Text">The analysed term.</param>
/// <param name="Position">Where it first stands in the normalised query.</param>
/// <param name="StopWord">Whether the language counts it a stop word.</param>
/// <param name="Identifier">Whether it is a number or an alphanumeric identifier.</param>
/// <param name="Emphasised">Whether it was capitalised or quoted.</param>
internal sealed record TermCandidate(string Text, int Position, bool StopWord, bool Identifier, bool Emphasised);

/// <summary>A weighted term of a query.</summary>
/// <param name="Text">The analysed term.</param>
/// <param name="Weight">Its weight; the weights of a query's terms add up to 1.</param>
/// <param name="Position">Where it first stands in the normalised query.</param>
/// <param name="StopWord">Whether it is a stop word.</param>
/// <param name="Identifier">Whether it is a number or an identifier.</param>
internal sealed record QueryTerm(string Text, double Weight, int Position, bool StopWord, bool Identifier);

/// <summary>A synonym a term added, with its weight.</summary>
internal sealed record QuerySynonym(string Term, string Synonym, double Weight);

/// <summary>A query after steps 1 to 7 of design document 06, section 5: what the recall and ranking steps use.</summary>
/// <param name="Query">The query as it was asked.</param>
/// <param name="Normalized">The normalised text.</param>
/// <param name="Language">The language it was analysed in, or null when it was detected per text.</param>
/// <param name="Terms">The kept terms, highest weight first.</param>
/// <param name="FineTokens">The fine-grained tokens that are not themselves terms.</param>
/// <param name="Synonyms">The synonyms the terms added.</param>
/// <param name="Phrases">The proximity phrases and the quoted exact phrases.</param>
/// <param name="Lexical">The full-text leg, or null when the query has no terms.</param>
internal sealed record AnalyzedQuery(
    string Query,
    string Normalized,
    string? Language,
    IReadOnlyList<QueryTerm> Terms,
    IReadOnlyList<string> FineTokens,
    IReadOnlyList<QuerySynonym> Synonyms,
    IReadOnlyList<PhraseTerm> Phrases,
    LexicalQuery? Lexical);

/// <summary>What a query is analysed for.</summary>
/// <param name="Query">The query.</param>
/// <param name="Language">The datasets' language tag; null to detect it.</param>
/// <param name="Workspace">The workspace, whose synonyms apply.</param>
/// <param name="Datasets">The datasets searched, whose statistics apply.</param>
internal sealed record QueryAnalysisRequest(string Query, string? Language, WorkspaceId? Workspace = null, IReadOnlyList<DatasetId>? Datasets = null);

/// <summary>Analyses a query (design document 06, section 5, steps 1 to 7).</summary>
internal interface IQueryAnalyzer
{
    Task<AnalyzedQuery> AnalyzeAsync(QueryAnalysisRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// How common terms are in the searched corpus, for <c>idf_corpus</c>, when the store can tell; a store that cannot
/// answers null and the general frequency stands in.
/// </summary>
internal interface ICorpusStatistics
{
    Task<IReadOnlyDictionary<string, double>?> InverseFrequenciesAsync(IReadOnlyCollection<string> terms, WorkspaceId? workspace, IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken);
}

/// <summary>The statistics of a store that keeps none.</summary>
internal sealed class NoCorpusStatistics : ICorpusStatistics
{
    public Task<IReadOnlyDictionary<string, double>?> InverseFrequenciesAsync(IReadOnlyCollection<string> terms, WorkspaceId? workspace, IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
}

/// <summary>
/// How rare a term is in general language (<c>idf_general</c>), from a bundled table of common words, most frequent
/// first, the rank standing in for the frequency (Zipf): the inverse document frequency rises with the logarithm of the
/// rank. A stop word the table does not hold counts as one of the most common words; any other term it does not hold is
/// rarer than all it does.
/// </summary>
internal static class GeneralTermStatistics
{
    private static readonly FrozenDictionary<string, int> _ranks = Ranks();

    /// <summary>The inverse document frequency of a term the table does not hold.</summary>
    public static double DefaultIdf { get; } = Idf(2 * _ranks.Count);

    /// <summary>The inverse document frequency of a stop word the table does not hold.</summary>
    public static double StopWordIdf { get; } = Idf(1);

    public static double Idf(string term, bool stopWord) =>
        _ranks.TryGetValue(term, out var rank) ? Idf(rank) : stopWord ? StopWordIdf : DefaultIdf;

    private static double Idf(int rank) => 1 + Math.Log(1 + rank);

    private static FrozenDictionary<string, int> Ranks()
    {
        using var stream = typeof(GeneralTermStatistics).Assembly.GetManifestResourceStream("PrismRag.Retrieval.Analysis.Resources.frequencies.en.txt")
            ?? throw new InvalidOperationException("The general term frequencies are not bundled.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in reader.ReadToEnd().Split('\n').Where(line => !line.StartsWith('#', StringComparison.Ordinal)).SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        {
            ranks.TryAdd(QueryNormalizer.Lower(word), ranks.Count + 1);
        }

        return ranks.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

/// <summary>Weighs a query's terms (design document 06, section 5, step 3).</summary>
internal interface ITermWeighter
{
    IReadOnlyList<QueryTerm> Weigh(IReadOnlyList<TermCandidate> candidates, IReadOnlyDictionary<string, double>? corpusIdf);
}

/// <summary>
/// <c>w(t) = (0.3 × idf_general(t) + 0.7 × idf_corpus(t)) × typeFactor(t)</c>, normalised so that the weights add up to
/// 1; <c>idf_corpus</c> is <c>idf_general</c> when the store has no statistics. The type factor is 2.0 for a number or an
/// identifier, 1.5 for a capitalised or quoted term, 0.1 for a stop word (unless quoted), 1.0 otherwise.
/// </summary>
internal sealed class TermWeighter(QueryAnalysisOptions options) : ITermWeighter
{
    public IReadOnlyList<QueryTerm> Weigh(IReadOnlyList<TermCandidate> candidates, IReadOnlyDictionary<string, double>? corpusIdf)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var raw = candidates.Select(candidate =>
        {
            var general = GeneralTermStatistics.Idf(candidate.Text, candidate.StopWord);
            var corpus = corpusIdf is not null && corpusIdf.TryGetValue(candidate.Text, out var known) ? known : general;
            return (Candidate: candidate, Weight: ((options.GeneralIdfShare * general) + (options.CorpusIdfShare * corpus)) * Factor(candidate));
        }).ToList();
        var total = raw.Sum(item => item.Weight);
        return total <= 0
            ? [.. raw.Select(item => new QueryTerm(item.Candidate.Text, 1.0 / raw.Count, item.Candidate.Position, item.Candidate.StopWord, item.Candidate.Identifier))]
            : [.. raw.Select(item => new QueryTerm(item.Candidate.Text, item.Weight / total, item.Candidate.Position, item.Candidate.StopWord, item.Candidate.Identifier))];
    }

    private double Factor(TermCandidate candidate) =>
        candidate.StopWord && !candidate.Emphasised ? options.StopWordFactor
        : candidate.Identifier ? options.IdentifierFactor
        : candidate.Emphasised ? options.EmphasisFactor
        : 1.0;
}

/// <summary>The synonyms of a term (design document 06, section 5, step 5), analysed as the term is.</summary>
internal interface ISynonymProvider
{
    Task<IReadOnlyList<string>> FindAsync(string term, ITextAnalyzer analyzer, string? language, WorkspaceId? workspace, CancellationToken cancellationToken);
}

/// <summary>The bundled synonyms of a language: a seed table of common words, analysed as the query is when first used.</summary>
internal sealed class BundledSynonymProvider : ISynonymProvider
{
    private readonly ConcurrentDictionary<(string Language, ITextAnalyzer Analyzer), FrozenDictionary<string, string[]>> _tables = new();

    public Task<IReadOnlyList<string>> FindAsync(string term, ITextAnalyzer analyzer, string? language, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        var primary = QueryNormalizer.Primary(language) ?? "en";
        var table = _tables.GetOrAdd((primary, analyzer), key => Load(key.Language, key.Analyzer));
        return Task.FromResult<IReadOnlyList<string>>(table.TryGetValue(term, out var found) ? found : []);
    }

    private static FrozenDictionary<string, string[]> Load(string language, ITextAnalyzer analyzer)
    {
        using var stream = typeof(BundledSynonymProvider).Assembly.GetManifestResourceStream($"PrismRag.Retrieval.Analysis.Resources.synonyms.{language}.txt");
        if (stream is null)
        {
            return FrozenDictionary<string, string[]>.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal));
        return Synonyms.Table(lines.Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2)
            .Select(parts => (parts[0], parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))), analyzer);
    }
}

/// <summary>The settings of retrieval that a workspace sets.</summary>
internal static class RetrievalSettingKeys
{
    /// <summary>A workspace's own synonyms, by term: they replace the bundled ones of the same term (FR-RET-007).</summary>
    public static readonly SettingKey<Dictionary<string, string[]>> Synonyms = new(
        "retrieval.synonyms",
        [],
        SettingScope.Workspace,
        "Synonyms the queries of the workspace search for too, by term; they replace the bundled synonyms of the same term.",
        value => value.Count > 10_000 || value.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value.Length > 20)
            ? "At most 10,000 terms, each named and with at most 20 synonyms."
            : null);
}

/// <summary>A workspace's own synonyms, from the setting <c>retrieval.synonyms</c>.</summary>
internal sealed class WorkspaceSynonymProvider(ISettings settings) : ISynonymProvider
{
    public async Task<IReadOnlyList<string>> FindAsync(string term, ITextAnalyzer analyzer, string? language, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        if (workspace is null)
        {
            return [];
        }

        var own = await settings.GetAsync(RetrievalSettingKeys.Synonyms, workspace, cancellationToken).ConfigureAwait(false);
        if (own.Count == 0)
        {
            return [];
        }

        return Synonyms.Table(own.Select(pair => (pair.Key, pair.Value)), analyzer).TryGetValue(term, out var found) ? found : [];
    }
}

/// <summary>A workspace's synonyms of a term where it has any, otherwise the bundled ones.</summary>
internal sealed class CompositeSynonymProvider(WorkspaceSynonymProvider workspace, BundledSynonymProvider bundled) : ISynonymProvider
{
    public async Task<IReadOnlyList<string>> FindAsync(string term, ITextAnalyzer analyzer, string? language, WorkspaceId? workspaceId, CancellationToken cancellationToken)
    {
        var own = await workspace.FindAsync(term, analyzer, language, workspaceId, cancellationToken).ConfigureAwait(false);
        return own.Count > 0 ? own : await bundled.FindAsync(term, analyzer, language, workspaceId, cancellationToken).ConfigureAwait(false);
    }
}

internal static class Synonyms
{
    // A table of synonyms with its terms and synonyms analysed as an index term is; a synonym of several words is left out.
    public static FrozenDictionary<string, string[]> Table(IEnumerable<(string Term, string[] Synonyms)> entries, ITextAnalyzer analyzer)
    {
        var table = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (term, synonyms) in entries)
        {
            if (Single(term, analyzer) is not { } key)
            {
                continue;
            }

            var analysed = synonyms.Select(synonym => Single(synonym, analyzer)).OfType<string>().Where(synonym => synonym != key).Distinct(StringComparer.Ordinal).ToArray();
            if (analysed.Length > 0)
            {
                table.TryAdd(key, analysed);
            }
        }

        return table.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string? Single(string text, ITextAnalyzer analyzer) =>
        analyzer.Analyze(text.Trim(), AnalysisMode.Index) is [var only] ? only.Text : null;
}

/// <summary>
/// The phrases of a query (design document 06, section 5, step 6): for each adjacent pair of kept terms, a proximity
/// phrase with the slop of the settings and a boost of 1.5 times the larger weight; each quoted segment becomes an
/// exact phrase.
/// </summary>
internal static class PhraseBuilder
{
    public static IReadOnlyList<PhraseTerm> Build(IReadOnlyList<QueryTerm> terms, IReadOnlyList<IReadOnlyList<string>> quoted, QueryAnalysisOptions options)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(quoted);
        ArgumentNullException.ThrowIfNull(options);
        var ordered = terms.Where(term => !term.StopWord).OrderBy(term => term.Position).ToList();
        var phrases = new List<PhraseTerm>();
        for (var index = 1; index < ordered.Count; index++)
        {
            var (left, right) = (ordered[index - 1], ordered[index]);
            phrases.Add(new PhraseTerm([left.Text, right.Text], options.PhraseSlop, options.PhraseBoost * Math.Max(left.Weight, right.Weight)));
        }

        var weights = terms.ToDictionary(term => term.Text, term => term.Weight, StringComparer.Ordinal);
        foreach (var words in quoted.Where(words => words.Count > 1))
        {
            var largest = words.Max(word => weights.GetValueOrDefault(word));
            phrases.Add(new PhraseTerm(words, 0, options.PhraseBoost * (largest > 0 ? largest : 1.0 / Math.Max(1, terms.Count))));
        }

        return phrases;
    }
}

/// <summary>
/// The full-text leg of a query (design document 06, section 5, step 7). The main terms carry the main group's boost
/// and the synonyms the synonyms' group boost times their weight; a fine-grained token that is not a term counts as
/// a match in fine-grained <c>text</c>, which weighs the fine boost against the text boost. The fields are
/// <c>keywords</c>, <c>questions</c>, <c>title</c> and <c>text</c> with their boosts; minimum-should-match is 30 %.
/// </summary>
internal static class LexicalQueryBuilder
{
    public static LexicalQuery? Build(AnalyzedQuery query, QueryAnalysisOptions options)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        if (query.Terms.Count == 0)
        {
            return null;
        }

        var terms = new List<WeightedTerm>();
        terms.AddRange(query.Terms.Select(term => new WeightedTerm(term.Text, term.Weight * options.MainTermBoost)));
        terms.AddRange(query.Synonyms.Select(synonym => new WeightedTerm(synonym.Synonym, synonym.Weight * options.SynonymBoost)));
        var smallest = query.Terms.Min(term => term.Weight);
        terms.AddRange(query.FineTokens.Select(token => new WeightedTerm(token, smallest * options.MainTermBoost * options.FineTextBoost / options.TextBoost)));
        return new LexicalQuery
        {
            Terms = [.. terms.GroupBy(term => term.Text, StringComparer.Ordinal).Select(group => new WeightedTerm(group.Key, group.Max(term => term.Weight)))],
            Phrases = query.Phrases,
            Fields =
            [
                new FieldBoost(IndexFields.Keywords, options.KeywordsExactBoost),
                new FieldBoost(IndexFields.Questions, options.QuestionsBoost),
                new FieldBoost(IndexFields.Title, options.TitleBoost),
                new FieldBoost(IndexFields.Text, options.TextBoost),
            ],
            MinimumShouldMatch = options.MinimumShouldMatch,
            RawText = query.Normalized,
        };
    }
}

/// <summary>
/// The query analyser (design document 06, section 5): normalises the query, analyses it with the datasets'
/// language's analyser, weighs and limits its terms, adds synonyms and phrases, and builds the full-text leg. A token
/// the analyser keeps for the index but drops for a query is a stop word; it stays a term, with a small weight.
/// </summary>
internal sealed class QueryAnalyzer(AnalyzerRegistry analyzers, ITermWeighter weighter, ISynonymProvider synonyms, ICorpusStatistics statistics, QueryAnalysisOptions options) : IQueryAnalyzer
{
    public async Task<AnalyzedQuery> AnalyzeAsync(QueryAnalysisRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = QueryNormalizer.Normalize(request.Query, request.Language);
        var analyzer = analyzers.For(request.Language);
        var candidates = Candidates(normalized, analyzer);
        var corpus = candidates.Count == 0
            ? null
            : await statistics.InverseFrequenciesAsync([.. candidates.Select(candidate => candidate.Text)], request.Workspace, request.Datasets ?? [], cancellationToken).ConfigureAwait(false);
        var terms = weighter.Weigh(candidates, corpus)
            .OrderByDescending(term => term.Weight).ThenBy(term => term.Position)
            .Take(options.MaximumTerms)
            .ToList();
        terms = Renormalised(terms);

        var kept = terms.Select(term => term.Text).ToHashSet(StringComparer.Ordinal);
        var fine = analyzer.Analyze(normalized.Text, AnalysisMode.Fine).Select(token => token.Text).Where(token => !kept.Contains(token)).Distinct(StringComparer.Ordinal).ToList();
        var found = new List<QuerySynonym>();
        foreach (var term in terms.Where(term => !term.Identifier && !term.StopWord))
        {
            var list = await synonyms.FindAsync(term.Text, analyzer, request.Language, request.Workspace, cancellationToken).ConfigureAwait(false);
            found.AddRange(list.Where(synonym => !kept.Contains(synonym)).Take(options.MaximumSynonymsPerTerm).Select(synonym => new QuerySynonym(term.Text, synonym, term.Weight * options.SynonymWeight)));
        }

        var quoted = normalized.Quoted.Select(span => (IReadOnlyList<string>)[.. analyzer.Analyze(normalized.Text.AsSpan(span.Start, span.Length), AnalysisMode.Index).Select(token => token.Text)]).ToList();
        var phrases = PhraseBuilder.Build(terms, quoted, options);
        var analysed = new AnalyzedQuery(request.Query, normalized.Text, request.Language, terms, fine, found, phrases, null);
        return analysed with { Lexical = LexicalQueryBuilder.Build(analysed, options) };
    }

    // The query's distinct terms, each with what decides its type factor.
    private static List<TermCandidate> Candidates(NormalizedQuery normalized, ITextAnalyzer analyzer)
    {
        if (normalized.Text.Length == 0)
        {
            return [];
        }

        var forQuery = analyzer.Analyze(normalized.Text, AnalysisMode.Query).Select(token => token.Start).ToHashSet();
        var byText = new Dictionary<string, TermCandidate>(StringComparer.Ordinal);
        foreach (var token in analyzer.Analyze(normalized.Text, AnalysisMode.Index))
        {
            var original = normalized.Cased.AsSpan(token.Start, Math.Min(token.Length, normalized.Cased.Length - token.Start));
            var candidate = new TermCandidate(
                token.Text,
                token.Start,
                StopWord: !forQuery.Contains(token.Start),
                Identifier: token.Text.Any(char.IsDigit),
                Emphasised: normalized.Quoted.Any(span => span.Contains(token.Start)) || (original.Length > 0 && char.IsUpper(original[0])));
            byText[token.Text] = byText.TryGetValue(token.Text, out var seen)
                ? seen with { StopWord = seen.StopWord && candidate.StopWord, Identifier = seen.Identifier || candidate.Identifier, Emphasised = seen.Emphasised || candidate.Emphasised }
                : candidate;
        }

        return [.. byText.Values];
    }

    // The weights of the kept terms add up to 1 again.
    private static List<QueryTerm> Renormalised(List<QueryTerm> terms)
    {
        var total = terms.Sum(term => term.Weight);
        return total <= 0 ? terms : [.. terms.Select(term => term with { Weight = term.Weight / total })];
    }
}
