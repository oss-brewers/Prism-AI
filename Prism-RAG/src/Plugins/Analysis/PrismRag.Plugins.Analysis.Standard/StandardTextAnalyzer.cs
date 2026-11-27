using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>
/// The standard analyser (ADR-023): compatibility normalisation (NFKC), case and accent folding, Unicode word
/// segmentation that keeps identifiers and numbers such as <c>AB-123</c> and <c>v2.1</c> whole, per-language stop
/// words, and a light stemmer for English, German, French and Spanish. Every token's offsets point into the text as
/// it was given. Analysing the tokens' own text again gives the same tokens.
/// </summary>
public sealed class StandardTextAnalyzer : ITextAnalyzer
{
    /// <summary>The id the analyser is known by.</summary>
    public const string AnalyzerId = "standard";

    /// <summary>The longest token kept; a longer run of letters is not a word anyone searches for.</summary>
    public const int MaximumTokenLength = 255;

    /// <summary>The value of a language that asks for the language of each text to be detected.</summary>
    public const string Auto = "auto";

    private static readonly ConcurrentDictionary<string, StandardTextAnalyzer> _byLanguage = new(StringComparer.OrdinalIgnoreCase);

    private readonly string? _language;

    /// <summary>The analyser that detects the language of each text it is given.</summary>
    public StandardTextAnalyzer()
        : this(Auto)
    {
    }

    private StandardTextAnalyzer(string? language) => _language = language;

    /// <inheritdoc />
    public AnalyzerDescriptor Descriptor { get; } = new(AnalyzerId, []);

    /// <summary>The language the analyser stems and removes stop words for; <see cref="Auto"/> to detect it, null for none.</summary>
    public string? Language => _language;

    /// <inheritdoc />
    public ITextAnalyzer ForLanguage(string? language)
    {
        var key = string.IsNullOrWhiteSpace(language) ? Auto : language.Trim();
        return _byLanguage.GetOrAdd(key, code => new StandardTextAnalyzer(code));
    }

    /// <inheritdoc />
    public IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode)
    {
        if (text.IsEmpty)
        {
            return [];
        }

        var source = text.ToString();
        var language = string.Equals(_language, Auto, StringComparison.OrdinalIgnoreCase) ? LanguageDetector.Detect(source, fallback: null) : _language;
        var stopWords = StopWords.For(language);
        var stemmer = Stemmers.For(language);
        var tokens = new List<AnalyzedToken>();

        foreach (var word in Segmenter.Words(source, language))
        {
            var folded = Fold(word.Text);
            if (folded.Length == 0 || folded.Length > MaximumTokenLength)
            {
                continue;
            }

            if (word.IsIdentifier)
            {
                tokens.Add(new AnalyzedToken(folded, word.Start, word.Length));
                if (mode == AnalysisMode.Fine)
                {
                    tokens.AddRange(word.Parts.Select(part => new AnalyzedToken(Fold(part.Text), part.Start, part.Length)).Where(part => part.Text.Length > 0 && part.Text != folded));
                }

                continue;
            }

            if (mode == AnalysisMode.Query && stopWords.Contains(folded))
            {
                continue;
            }

            tokens.Add(new AnalyzedToken(stemmer(folded), word.Start, word.Length));
        }

        return tokens;
    }

    /// <summary>Lower case without accents, <c>ß</c> as <c>ss</c>: the form tokens and stop words are compared in.</summary>
    internal static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                continue;
            }

            var lower = Rune.ToLowerInvariant(rune);
            if (lower.Value == 'ß')
            {
                folded.Append("ss");
            }
            else
            {
                folded.Append(lower.ToString());
            }
        }

        return folded.ToString().Normalize(NormalizationForm.FormC);
    }
}
