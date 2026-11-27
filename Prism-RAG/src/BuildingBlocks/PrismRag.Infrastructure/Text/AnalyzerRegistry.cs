using PrismRag.Abstractions.Documents;

namespace PrismRag.Infrastructure.Text;

/// <summary>
/// Chooses the text analyser for a language (ADR-023): an analyser that names the language among those it serves, or
/// else one that serves any language, the standard analyser, bound to the language by <see cref="ITextAnalyzer.ForLanguage"/>.
/// It is the one way the platform gets an analyser, so that query analysis, ranking and citation matching all
/// tokenise as the index does.
/// </summary>
/// <param name="analyzers">The analysers the plugins registered.</param>
public sealed class AnalyzerRegistry(IEnumerable<ITextAnalyzer> analyzers)
{
    private readonly ITextAnalyzer[] _analyzers = [.. analyzers ?? throw new ArgumentNullException(nameof(analyzers))];

    /// <summary>The analyser of a language code such as <c>de</c> or <c>pt-BR</c>; <c>auto</c> or null to detect the language of each text.</summary>
    /// <exception cref="InvalidOperationException">No analyser serves the language and none serves every language: the standard analyser is not loaded.</exception>
    public ITextAnalyzer For(string? language)
    {
        var primary = string.IsNullOrWhiteSpace(language) ? null : language.Split('-', 2)[0].Trim();
        var chosen = (primary is null ? null : _analyzers.FirstOrDefault(analyzer =>
                analyzer.Descriptor.Languages.Any(served => string.Equals(served, language, StringComparison.OrdinalIgnoreCase) || string.Equals(served, primary, StringComparison.OrdinalIgnoreCase))))
            ?? _analyzers.FirstOrDefault(analyzer => analyzer.Descriptor.Languages.Count == 0)
            ?? throw new InvalidOperationException(
                $"No text analyser serves the language '{language ?? "auto"}', and none serves every language. Enable the plugin 'analysis.standard'.");
        return chosen.ForLanguage(language);
    }
}
