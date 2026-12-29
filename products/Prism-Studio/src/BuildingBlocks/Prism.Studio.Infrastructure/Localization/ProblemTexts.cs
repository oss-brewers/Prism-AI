using System.Globalization;

namespace Prism.Studio.Infrastructure.Localization;

/// <summary>Each problem code in words (T12.6; L09, section 6): a title that says what happened, the pattern of the detail with its placeholders, and
/// the next step, in every language there is a file for (<c>Localization/problems.{language}.json</c>). <see cref="Api.ProblemMapping"/> gives a
/// problem its code's title; the error reference of the documents is written from the English file.</summary>
public static class ProblemTexts
{
    private static readonly Lazy<ResourceStrings> Strings = new(() => new ResourceStrings(typeof(ProblemTexts).Assembly, "Prism.Studio.Infrastructure.Localization.problems"));

    /// <summary>The texts of every language.</summary>
    public static ResourceStrings All => Strings.Value;

    /// <summary>The codes the English file has words for, in order.</summary>
    public static IReadOnlyList<string> Codes =>
        [.. All.KeysOf(PlatformLanguages.Source).Where(k => k.EndsWith(".title", StringComparison.Ordinal)).Select(k => k[..^".title".Length]).Order(StringComparer.Ordinal)];

    /// <summary>A code's title in a culture's language, or null for a code without words (a component's, passed through).</summary>
    public static string? Title(string code, CultureInfo? culture = null) => Text(code, "title", culture);

    /// <summary>The pattern of a code's detail, with <c>{placeholder}</c> where the problem's detail names a value; null for a code without words.</summary>
    public static string? Detail(string code, CultureInfo? culture = null) => Text(code, "detail", culture);

    /// <summary>What to do next after a code; null for a code without words.</summary>
    public static string? Next(string code, CultureInfo? culture = null) => Text(code, "next", culture);

    private static string? Text(string code, string part, CultureInfo? culture)
    {
        ArgumentNullException.ThrowIfNull(code);
        var key = code + "." + part;
        return All.KeysOf(PlatformLanguages.Source).Contains(key) ? All.Get(key, culture ?? CultureInfo.CurrentUICulture) : null;
    }
}
