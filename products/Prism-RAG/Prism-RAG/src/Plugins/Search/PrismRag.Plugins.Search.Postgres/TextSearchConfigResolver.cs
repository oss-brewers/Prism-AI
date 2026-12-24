using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// Which PostgreSQL text-search configuration analyses a record, by the language code in its <c>lang</c> field. A
/// language without a configuration of its own, and a record without a language, use <c>simple</c>, which folds
/// case and keeps every word. The same map is installed in the database as <c>prismrag_search_config</c>, which the
/// generated columns call, and is used here to analyse a query for every configuration a record may have.
/// </summary>
public static class TextSearchConfigResolver
{
    /// <summary>The configuration of a language without one of its own.</summary>
    public const string Fallback = "simple";

    /// <summary>Language codes (ISO 639-1) and the built-in configurations of PostgreSQL 13 and later that serve them.</summary>
    public static FrozenDictionary<string, string> Languages { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ar"] = "arabic",
        ["da"] = "danish",
        ["de"] = "german",
        ["el"] = "greek",
        ["en"] = "english",
        ["es"] = "spanish",
        ["fi"] = "finnish",
        ["fr"] = "french",
        ["ga"] = "irish",
        ["hu"] = "hungarian",
        ["id"] = "indonesian",
        ["it"] = "italian",
        ["lt"] = "lithuanian",
        ["nb"] = "norwegian",
        ["ne"] = "nepali",
        ["nl"] = "dutch",
        ["nn"] = "norwegian",
        ["no"] = "norwegian",
        ["pt"] = "portuguese",
        ["ro"] = "romanian",
        ["ru"] = "russian",
        ["sv"] = "swedish",
        ["ta"] = "tamil",
        ["tr"] = "turkish",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every configuration a record may be analysed with, the fallback first.</summary>
    public static IReadOnlyList<string> Configurations { get; } = [Fallback, .. Languages.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The configuration of a language code such as <c>en</c> or <c>pt-BR</c>; the fallback for any other.</summary>
    public static string Resolve(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Fallback;
        }

        return Languages.GetValueOrDefault(language.Split('-', 2)[0].Trim(), Fallback);
    }

    /// <summary>The body of the SQL function that maps a language code the same way.</summary>
    internal static string SqlCases()
    {
        var cases = new StringBuilder();
        foreach (var (code, configuration) in Languages.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            cases.Append(CultureInfo.InvariantCulture, $"        WHEN '{code}' THEN '{configuration}'::regconfig\n");
        }

        return cases.ToString();
    }
}
