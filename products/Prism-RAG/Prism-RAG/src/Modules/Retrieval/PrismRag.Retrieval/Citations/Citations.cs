using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Text;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Ranking;

namespace PrismRag.Retrieval.Citations;

/// <summary>The numbers of similarity attribution (design document 06, section 13, stage B), each with the default the design gives.</summary>
internal sealed class AttributionOptions
{
    /// <summary>The threshold of the first round.</summary>
    public double InitialThreshold { get; set; } = 0.63;

    /// <summary>What the threshold is multiplied by after a round that attached nothing.</summary>
    public double Decay { get; set; } = 0.8;

    /// <summary>The threshold a round must stay above.</summary>
    public double Floor { get; set; } = 0.3;

    /// <summary>The share of the sentence's best similarity a source must reach to be kept beside it.</summary>
    public double BestShare { get; set; } = 0.99;

    /// <summary>The most sources one sentence cites.</summary>
    public int MaximumSources { get; set; } = 4;

    /// <summary>The weight of the cosine in the hybrid similarity; the keyword similarity has the rest.</summary>
    public double VectorWeight { get; set; } = 0.9;

    /// <summary>The fewest tokens a sentence must have to be attributed.</summary>
    public int MinimumTokens { get; set; } = 5;

    /// <summary>The first problem of the settings, or null when they are valid.</summary>
    public string? Problem() =>
        new[] { InitialThreshold, Decay, Floor, BestShare, VectorWeight }.Any(value => value is < 0 or > 1) ? "The thresholds, the decay, the share of the best and the vector weight are from 0 to 1."
        : Decay >= 1 || Floor >= InitialThreshold ? "The decay is below 1, and the floor below the initial threshold, so that the descent ends."
        : MaximumSources < 1 || MinimumTokens < 1 ? "A sentence cites at least one source and has at least one token."
        : null;
}

/// <summary>The sources supplied for one answer, by their numbers; a citation of any other number is not kept.</summary>
internal sealed class CitationRegistry
{
    private readonly Dictionary<int, SuppliedSource> _sources = [];

    public CitationRegistry(IEnumerable<SuppliedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (!_sources.TryAdd(source.Id, source))
            {
                throw new ArgumentException($"Two sources have the number {source.Id.ToString(CultureInfo.InvariantCulture)}.", nameof(sources));
            }
        }
    }

    public IReadOnlyCollection<SuppliedSource> Sources => _sources.Values;

    public bool Contains(int id) => _sources.ContainsKey(id);

    public SuppliedSource? Find(int id) => _sources.GetValueOrDefault(id);
}

/// <summary>A region of a text that is code or a table, where nothing is a marker or a sentence.</summary>
internal readonly record struct TextRegion(int Start, int End);

/// <summary>The code blocks, inline code and table rows of a Markdown text.</summary>
internal static partial class TextRegions
{
    public static IReadOnlyList<TextRegion> Skipped(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var regions = new List<TextRegion>();
        foreach (Match block in FencedBlock().Matches(text))
        {
            regions.Add(new TextRegion(block.Index, block.Index + block.Length));
        }

        // Inline code within a block adds a region inside another, which changes nothing.
        foreach (Match code in InlineCode().Matches(text))
        {
            regions.Add(new TextRegion(code.Index, code.Index + code.Length));
        }

        foreach (Match row in TableRow().Matches(text))
        {
            regions.Add(new TextRegion(row.Index, row.Index + row.Length));
        }

        return regions;
    }

    public static bool Inside(IReadOnlyList<TextRegion> regions, int position) => At(regions, position) is not null;

    /// <summary>The region a position is in, the one that ends last when several hold it; null when it is in none.</summary>
    public static TextRegion? At(IReadOnlyList<TextRegion> regions, int position)
    {
        ArgumentNullException.ThrowIfNull(regions);
        TextRegion? found = null;
        foreach (var region in regions)
        {
            if (position >= region.Start && position < region.End && (found is null || region.End > found.Value.End))
            {
                found = region;
            }
        }

        return found;
    }

    [GeneratedRegex(@"(?ms)^[ \t]*(```|~~~).*?(^[ \t]*\1[ \t]*$|\z)")]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"`[^`\n]+`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"(?m)^[ \t]*\|.*\|[ \t]*$")]
    private static partial Regex TableRow();
}

/// <summary>A marker the parser kept: where it stood in the text without markers, and the sources it named.</summary>
internal sealed record ParsedMarker(int Position, IReadOnlyList<int> Sources);

/// <summary>An answer without its markers, and the markers that named a supplied source.</summary>
internal sealed record ParsedAnswer(string Text, IReadOnlyList<ParsedMarker> Markers);

/// <summary>
/// Stage A, the markers (design document 06, section 13): <c>[ID:n]</c>, several in one bracket or side by side, and a
/// bare <c>[n]</c> only where it cannot be a list index, a footnote or a link. A marker in code is text. Every marker is
/// removed with the space before it; one that names no supplied source is dropped, and markers side by side are merged.
/// </summary>
internal static partial class MarkerParser
{
    public static ParsedAnswer Parse(string answer, Func<int, bool> supplied)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(supplied);
        var skipped = TextRegions.Skipped(answer);
        var footnotes = FootnoteDefinition().Matches(answer).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var builder = new StringBuilder(answer.Length);
        var markers = new List<ParsedMarker>();
        var position = 0;
        foreach (Match match in Marker().Matches(answer))
        {
            if (TextRegions.Inside(skipped, match.Index) || !IsMarker(answer, match, footnotes))
            {
                continue;
            }

            var before = answer.AsSpan(position, match.Index - position);
            var kept = before.TrimEnd(" \t");
            builder.Append(kept);
            var at = builder.Length;
            var sources = Numbers(match).Where(supplied).Distinct().Order().ToList();
            if (sources.Count > 0)
            {
                if (markers.Count > 0 && markers[^1].Position == at)
                {
                    markers[^1] = markers[^1] with { Sources = [.. markers[^1].Sources.Concat(sources).Distinct().Order()] };
                }
                else
                {
                    markers.Add(new ParsedMarker(at, sources));
                }
            }

            position = match.Index + match.Length;
        }

        builder.Append(answer.AsSpan(position));
        return new ParsedAnswer(builder.ToString(), markers);
    }

    // [ID:n] always; a bare [n] only after text on its line, not before ":" (a footnote) or "(" (a link), and not when the
    // answer defines a footnote of that number.
    private static bool IsMarker(string answer, Match match, HashSet<string> footnotes)
    {
        if (match.Groups["id"].Success)
        {
            return true;
        }

        var next = match.Index + match.Length < answer.Length ? answer[match.Index + match.Length] : '\0';
        if (next is ':' or '(' || footnotes.Contains(match.Groups["bare"].Value))
        {
            return false;
        }

        var lineStart = answer.LastIndexOf('\n', Math.Max(0, match.Index - 1), StringComparison.Ordinal) + 1;
        return match.Index > lineStart && !string.IsNullOrWhiteSpace(answer[lineStart..match.Index]) && !ListLead().IsMatch(answer[lineStart..match.Index]);
    }

    private static IEnumerable<int> Numbers(Match match)
    {
        var digits = match.Groups["id"].Success ? match.Groups["id"].Value : match.Groups["bare"].Value;
        foreach (var part in digits.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var number = IdPrefix().Replace(part, string.Empty);
            if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                yield return id;
            }
        }
    }

    [GeneratedRegex(@"\[\s*(?:(?<id>ID\s*:\s*\d+(?:\s*,\s*(?:ID\s*:\s*)?\d+)*)|(?<bare>\d{1,4}))\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    [GeneratedRegex(@"(?im)^[ \t]*\[(\d{1,4})\]:")]
    private static partial Regex FootnoteDefinition();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])?\s*$")]
    private static partial Regex ListLead();

    [GeneratedRegex(@"(?i)^ID\s*:\s*")]
    private static partial Regex IdPrefix();
}

/// <summary>A sentence of an answer: its span, and whether it is long enough to be attributed by similarity.</summary>
internal sealed record Sentence(int Start, int End, bool Attributable);

/// <summary>
/// The sentences of an answer (design document 06, section 13): split after <c>.</c>, <c>!</c> or <c>?</c> followed by a
/// space or the end, after the CJK stops without a space, and at line breaks between paragraphs and list items; not after
/// an abbreviation, an initial or within a number. Code blocks and tables are no sentences, and a sentence with fewer
/// tokens than the minimum is not attributed.
/// </summary>
internal static class SentenceSegmenter
{
    /// <summary>The words a full stop after which ends no sentence.</summary>
    public static readonly IReadOnlySet<string> Abbreviations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "e.g", "i.e", "etc", "vs", "cf", "mr", "mrs", "ms", "dr", "prof", "st", "no", "fig", "approx", "inc", "ltd", "co", "jr", "sr", "z.b", "usw", "bzw", "ca", "p", "pp",
    };

    public static IReadOnlyList<Sentence> Split(string text, ITextAnalyzer analyzer, int minimumTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(analyzer);
        var skipped = TextRegions.Skipped(text);
        var sentences = new List<Sentence>();
        var start = 0;
        void Close(int end)
        {
            var (from, to) = Trim(text, start, end);
            if (to > from && !TextRegions.Inside(skipped, from))
            {
                sentences.Add(new Sentence(from, to, analyzer.Analyze(text.AsSpan(from, to - from), AnalysisMode.Index).Count >= minimumTokens));
            }

            start = end;
        }

        for (var index = 0; index < text.Length; index++)
        {
            if (TextRegions.At(skipped, index) is { } region)
            {
                // The text before the region is a sentence of its own, and the region none.
                Close(index);
                index = region.End - 1;
                start = region.End;
                continue;
            }

            var character = text[index];
            if (character is '。' or '！' or '？')
            {
                Close(index + 1);
            }
            else if (character is '.' or '!' or '?' && Ends(text, index))
            {
                Close(index + 1);
            }
            else if (character == '\n' && (NextIsBreak(text, index) || NextIsListItem(text, index)))
            {
                Close(index + 1);
            }
        }

        Close(text.Length);
        return sentences;
    }

    // A stop ends a sentence before a space or the end, unless it follows an abbreviation or a single letter.
    private static bool Ends(string text, int index)
    {
        if (index + 1 < text.Length && !char.IsWhiteSpace(text[index + 1]) && text[index + 1] is not ('"' or '\'' or ')' or '”' or '’'))
        {
            return false;
        }

        if (text[index] != '.')
        {
            return true;
        }

        // The stop of a numbered item, a number that leads its line, ends nothing.
        var digits = index;
        while (digits > 0 && char.IsDigit(text[digits - 1]))
        {
            digits--;
        }

        if (digits < index && (text.AsSpan(0, digits).TrimEnd(" \t").EndsWith("\n", StringComparison.Ordinal) || text.AsSpan(0, digits).IsWhiteSpace()))
        {
            return false;
        }

        var wordStart = index;
        while (wordStart > 0 && (char.IsLetter(text[wordStart - 1]) || text[wordStart - 1] == '.'))
        {
            wordStart--;
        }

        var word = text[wordStart..index];
        return !(Abbreviations.Contains(word) || (word.Length == 1 && char.IsUpper(word[0])));
    }

    private static bool NextIsBreak(string text, int index)
    {
        var next = index + 1;
        while (next < text.Length && text[next] is ' ' or '\t' or '\r')
        {
            next++;
        }

        return next >= text.Length || text[next] == '\n';
    }

    private static bool NextIsListItem(string text, int index)
    {
        var next = index + 1;
        while (next < text.Length && text[next] is ' ' or '\t')
        {
            next++;
        }

        return next < text.Length && (text[next] is '-' or '*' or '+' || (char.IsDigit(text[next]) && text.AsSpan(next).IndexOfAny(". )") is > 0 and < 4));
    }

    private static (int From, int To) Trim(string text, int from, int to)
    {
        while (from < to && char.IsWhiteSpace(text[from]))
        {
            from++;
        }

        while (to > from && char.IsWhiteSpace(text[to - 1]))
        {
            to--;
        }

        return (from, to);
    }
}

/// <summary>A source as stage B compares a sentence with it: its vector and its tokens.</summary>
internal sealed record AttributionCandidate(int Source, ReadOnlyMemory<float> Vector, TokenCounts Tokens);

/// <summary>
/// Stage B (design document 06, section 13): the hybrid similarity <c>0.9 × cosine + 0.1 × keywordSim</c> of a sentence
/// to each source, and threshold descent from 0.63, by 0.8 a round while above 0.3, keeping the sources at or above the
/// threshold and within 0.99 of the best, at most 4.
/// </summary>
internal static class SimilarityAttributor
{
    public static double Similarity(ReadOnlySpan<float> sentence, IReadOnlyList<QueryTerm> terms, AttributionCandidate source, AttributionOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        return (options.VectorWeight * SemanticSimilarity.Cosine(sentence, source.Vector.Span))
            + ((1 - options.VectorWeight) * KeywordSimilarity.Compute(terms, source.Tokens, saturation: 1));
    }

    public static IReadOnlyList<int> Attribute(ReadOnlyMemory<float> sentence, IReadOnlyList<QueryTerm> terms, IReadOnlyList<AttributionCandidate> sources, AttributionOptions options)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(options);
        if (sources.Count == 0)
        {
            return [];
        }

        var scored = sources.Select(source => (source.Source, Score: Similarity(sentence.Span, terms, source, options))).ToList();
        var best = scored.Max(entry => entry.Score);
        for (var threshold = options.InitialThreshold; threshold > options.Floor; threshold *= options.Decay)
        {
            var kept = scored.Where(entry => entry.Score >= threshold && entry.Score >= options.BestShare * best).ToList();
            if (kept.Count > 0)
            {
                return [.. kept.OrderByDescending(entry => entry.Score).ThenBy(entry => entry.Source).Take(options.MaximumSources).Select(entry => entry.Source).Order()];
            }
        }

        return [];
    }

    /// <summary>The tokens of a text, each counted once per occurrence.</summary>
    public static TokenCounts TokensOf(string text, ITextAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        var counts = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var token in analyzer.Analyze(text, AnalysisMode.Index))
        {
            counts[token.Text] = counts.GetValueOrDefault(token.Text) + 1;
        }

        return new TokenCounts(counts);
    }

    /// <summary>The distinct tokens of a sentence as terms of equal weight.</summary>
    public static IReadOnlyList<QueryTerm> TermsOf(string text, ITextAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        return [.. analyzer.Analyze(text, AnalysisMode.Index).Select(token => token.Text).Distinct(StringComparer.Ordinal).Select((token, index) => new QueryTerm(token, 1, index, false, false))];
    }
}

/// <summary>The text of a cited answer with <c>[n]</c> markers at the end of each span, before its closing stop.</summary>
internal static class InlineMarkerRenderer
{
    public static string Render(CitedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var builder = new StringBuilder(answer.Text);
        foreach (var span in answer.Citations.OrderByDescending(span => span.End).ThenByDescending(span => span.Start))
        {
            var at = span.End;
            while (at > span.Start && answer.Text[at - 1] is '.' or '!' or '?' or '。' or '！' or '？')
            {
                at--;
            }

            var markers = string.Concat(span.Sources.Order().Select(source => $"[{source.ToString(CultureInfo.InvariantCulture)}]"));
            builder.Insert(at, " " + markers);
        }

        return builder.ToString();
    }
}

/// <summary>
/// Citations (<see cref="ICitationService"/>): stage A keeps the markers that name a supplied source and attaches each
/// to the sentence it ends or the nearest before it; stage B attributes the attributable sentences left uncited, with one
/// embedding call for them and the sources without a vector, and is skipped when the model cannot be reached.
/// </summary>
internal sealed class CitationService(IModelResolver models, AnalyzerRegistry analyzers, AttributionOptions attribution) : ICitationService
{
    /// <summary>The feature that model calls are counted against.</summary>
    public const string Feature = "retrieval.citations";

    public async Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(options);
        var registry = new CitationRegistry(sources);
        var parsed = MarkerParser.Parse(answer, registry.Contains);
        if (!options.Enabled || sources.Count == 0)
        {
            return new CitedAnswer(parsed.Text, [], []);
        }

        var analyzer = analyzers.For(options.Language ?? "en");
        var sentences = SentenceSegmenter.Split(parsed.Text, analyzer, attribution.MinimumTokens);
        var cited = new SortedDictionary<int, SortedSet<int>>();
        foreach (var marker in parsed.Markers)
        {
            var index = Owner(sentences, marker.Position);
            if (index >= 0)
            {
                Cite(cited, index, marker.Sources);
            }
        }

        var uncited = Enumerable.Range(0, sentences.Count).Where(index => sentences[index].Attributable && !cited.ContainsKey(index)).ToList();
        if (options.Similarity && uncited.Count > 0)
        {
            await AttributeBySimilarityAsync(parsed.Text, sentences, uncited, registry, analyzer, options, cited, cancellationToken).ConfigureAwait(false);
        }

        var citations = cited.Select(entry => new CitationSpan(sentences[entry.Key].Start, sentences[entry.Key].End, [.. entry.Value])).ToList();
        var sourceRefs = citations.SelectMany(citation => citation.Sources).Distinct().Order()
            .Select(id => registry.Find(id)!)
            .Select(source => new SourceRef(source.Id, source.Kind, source.ChunkId, source.Document, source.DocumentName, source.Dataset, source.Pages, source.Positions, source.Score, source.SourceUrl, source.Text))
            .ToList();
        return new CitedAnswer(parsed.Text, citations, sourceRefs);
    }

    public string RenderInline(CitedAnswer answer) => InlineMarkerRenderer.Render(answer);

    // The sentence a marker belongs to: the last one that starts before it, the first when none does, and none without
    // sentences. A marker at the very start of a sentence ends the one before.
    private static int Owner(IReadOnlyList<Sentence> sentences, int position)
    {
        var index = sentences.Count - 1;
        while (index > 0 && sentences[index].Start >= position)
        {
            index--;
        }

        return index;
    }

    private static void Cite(SortedDictionary<int, SortedSet<int>> cited, int sentence, IEnumerable<int> sources)
    {
        if (!cited.TryGetValue(sentence, out var known))
        {
            known = [];
            cited[sentence] = known;
        }

        known.UnionWith(sources);
    }

    private async Task AttributeBySimilarityAsync(string text, IReadOnlyList<Sentence> sentences, List<int> uncited, CitationRegistry registry, ITextAnalyzer analyzer, CitationOptions request, SortedDictionary<int, SortedSet<int>> cited, CancellationToken cancellationToken)
    {
        var needing = registry.Sources.Where(source => source.Vector.IsEmpty).ToList();
        var inputs = uncited.Select(index => text[sentences[index].Start..sentences[index].End]).Concat(needing.Select(source => source.Text)).ToList();
        GeneratedEmbeddings<Embedding<float>> embeddings;
        try
        {
            var model = request.EmbeddingModel is { } named && ModelRef.TryParse(named, out var parsed) ? parsed : (ModelRef?)null;
            var generator = await models.GetEmbeddingGeneratorAsync(model, new ModelUse(Feature), cancellationToken).ConfigureAwait(false);
            embeddings = await generator.GenerateAsync(inputs, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ModelResolutionException or PortException or HttpRequestException)
        {
            // Without the model the answer keeps the citations its markers gave.
            return;
        }

        if (embeddings.Count != inputs.Count)
        {
            return;
        }

        var vectors = needing.Select((source, index) => (source.Id, embeddings[uncited.Count + index].Vector)).ToDictionary(entry => entry.Id, entry => entry.Vector);
        var candidates = registry.Sources
            .Select(source => new AttributionCandidate(source.Id, source.Vector.IsEmpty ? vectors[source.Id] : source.Vector, SimilarityAttributor.TokensOf(source.Text, analyzer)))
            .ToList();
        for (var position = 0; position < uncited.Count; position++)
        {
            var sentence = sentences[uncited[position]];
            var terms = SimilarityAttributor.TermsOf(text[sentence.Start..sentence.End], analyzer);
            var attributed = SimilarityAttributor.Attribute(embeddings[position].Vector, terms, candidates, attribution);
            if (attributed.Count > 0)
            {
                Cite(cited, uncited[position], attributed);
            }
        }
    }
}
