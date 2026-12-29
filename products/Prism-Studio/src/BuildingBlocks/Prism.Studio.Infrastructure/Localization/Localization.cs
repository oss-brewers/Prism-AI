using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Prism.Studio.Infrastructure.Localization;

/// <summary>
/// The languages the platform speaks (FR-ADM-013): English, the source language, and the translations of the web
/// client, which the server's own texts (problem titles, emails) follow. The German, French, Spanish and Arabic texts
/// await a review by native speakers.
/// </summary>
public static class PlatformLanguages
{
    /// <summary>The source language, and the one a missing text falls back to.</summary>
    public const string Source = "en";

    /// <summary>The languages there are texts in, by their two-letter code.</summary>
    public static IReadOnlyList<string> Supported { get; } = ["en", "de", "fr", "es", "ar"];

    /// <summary>
    /// The language of a locale such as <c>de-AT</c>, as a neutral culture: its language when the platform speaks it,
    /// otherwise English.
    /// </summary>
    public static CultureInfo Of(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return CultureInfo.GetCultureInfo(Source);
        }

        return CultureInfo.GetCultureInfo(Spoken(locale) ?? Source);
    }

    /// <summary>The language of an <c>Accept-Language</c> header: the first, by quality, that the platform speaks; else English.</summary>
    public static CultureInfo OfAcceptLanguage(IList<StringWithQualityHeaderValue>? accepted)
    {
        var spoken = (accepted ?? [])
            .Where(language => language.Value.HasValue && (language.Quality ?? 1) > 0)
            .OrderByDescending(language => language.Quality ?? 1)
            .Select(language => language.Value.Value!)
            .FirstOrDefault(language => Spoken(language) is not null);
        return Of(spoken);
    }

    /// <summary>The supported language of a locale, by its first subtag, or null when the platform does not speak it.</summary>
    private static string? Spoken(string locale)
    {
        var primary = locale.Split('-', '_')[0];
        return Supported.FirstOrDefault(language => string.Equals(language, primary, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Sets the language of each request's texts from its <c>Accept-Language</c> header: the user interface culture
    /// only, so that the formats of values the server writes stay as they are. It is the first middleware, so that the
    /// problems the exception handler writes are in the language too.
    /// </summary>
    public static IApplicationBuilder UsePrismStudioLanguage(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            CultureInfo.CurrentUICulture = OfAcceptLanguage(context.Request.GetTypedHeaders().AcceptLanguage);
            await next(context).ConfigureAwait(false);
        });
}

/// <summary>
/// Texts in each language, read from JSON files embedded in an assembly: <c>{name}.{language}.json</c>, each an object
/// of keys and strings. A text missing in a language is the English one.
/// </summary>
public sealed class ResourceStrings
{
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _byLanguage;

    /// <summary>Reads the texts of every supported language that has a file.</summary>
    /// <param name="assembly">The assembly the files are embedded in.</param>
    /// <param name="name">The logical name of the files without the language and extension, such as <c>Prism.Studio.Infrastructure.Localization.problems</c>.</param>
    public ResourceStrings(Assembly assembly, string name)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var byLanguage = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var language in PlatformLanguages.Supported)
        {
            using var stream = assembly.GetManifestResourceStream($"{name}.{language}.json");
            if (stream is not null)
            {
                byLanguage[language] = (JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? []).ToFrozenDictionary(StringComparer.Ordinal);
            }
        }

        if (!byLanguage.ContainsKey(PlatformLanguages.Source))
        {
            throw new InvalidOperationException($"There are no English texts in {name}.en.json.");
        }

        _byLanguage = byLanguage.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The languages there is a file for.</summary>
    public IReadOnlyCollection<string> Languages => _byLanguage.Keys;

    /// <summary>The keys of a language's file.</summary>
    public IReadOnlyCollection<string> KeysOf(string language) => _byLanguage.TryGetValue(language, out var texts) ? texts.Keys : [];

    /// <summary>The text of a key in a culture's language, or in English when that language does not have it.</summary>
    public string Get(string key, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var language = PlatformLanguages.Of(culture.Name).Name;
        if (_byLanguage.TryGetValue(language, out var texts) && texts.TryGetValue(key, out var text))
        {
            return text;
        }

        return _byLanguage[PlatformLanguages.Source].TryGetValue(key, out var english)
            ? english
            : throw new KeyNotFoundException($"There is no English text for {key}.");
    }

    /// <summary>The English key whose text is the one given, if any: to translate a text that was written in English.</summary>
    public string? KeyOfEnglish(string? text) =>
        text is null ? null : _byLanguage[PlatformLanguages.Source].FirstOrDefault(entry => string.Equals(entry.Value, text, StringComparison.Ordinal)).Key;
}
