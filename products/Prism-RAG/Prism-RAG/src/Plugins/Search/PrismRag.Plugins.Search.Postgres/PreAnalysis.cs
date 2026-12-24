using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The text of a record in a language PostgreSQL has no text-search configuration for, such as Chinese, analysed by the
/// platform's analyser of that language (design document 03, section 6: a store without the analysis of a language
/// indexes the tokens an <see cref="ITextAnalyzer"/> makes). The tokens of each text field are written, separated by
/// spaces, under <see cref="SearchPostgresSchema.TokensKey"/>, which the field's column reads with the <c>simple</c>
/// configuration; a query term the platform analysed with the same analyser matches them. Without such an analyser the
/// text is analysed as it is.
/// </summary>
internal sealed class PreAnalysis(IEnumerable<ITextAnalyzer> analyzers)
{
    private readonly ITextAnalyzer[] _analyzers = [.. analyzers];

    /// <summary>The fields with the tokens of their text added, when the record's language needs them and an analyser serves it.</summary>
    public IReadOnlyDictionary<string, object?> With(IReadOnlyDictionary<string, object?> fields, CollectionSchema schema)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(schema);
        if (AnalyzerFor(fields.GetValueOrDefault(IndexFields.Language) as string) is not { } analyzer)
        {
            return fields;
        }

        var tokens = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in schema.Fields.Where(field => field.Type == FieldType.Text))
        {
            var texts = fields.GetValueOrDefault(field.Name) switch
            {
                string text => [text],
                IEnumerable<string> list => list,
                _ => [],
            };
            var analysed = string.Join('\n', texts.Select(text => string.Join(' ', analyzer.Analyze(text, AnalysisMode.Index).Select(token => token.Text))));
            if (analysed.Length > 0)
            {
                tokens[field.Name] = analysed;
            }
        }

        return tokens.Count == 0 ? fields : new Dictionary<string, object?>(fields, StringComparer.Ordinal) { [SearchPostgresSchema.TokensKey] = tokens };
    }

    // The analyser that names the language among those it serves, for a language PostgreSQL has no configuration for.
    private ITextAnalyzer? AnalyzerFor(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || TextSearchConfigResolver.Resolve(language) != TextSearchConfigResolver.Fallback)
        {
            return null;
        }

        var primary = language.Split('-', 2)[0].Trim();
        return _analyzers.FirstOrDefault(analyzer => analyzer.Descriptor.Languages.Any(served => string.Equals(served, primary, StringComparison.OrdinalIgnoreCase)))
            ?.ForLanguage(language);
    }
}
