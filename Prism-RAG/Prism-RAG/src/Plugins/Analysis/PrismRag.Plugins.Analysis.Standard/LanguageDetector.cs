using System.Collections.Frozen;
using System.Text;

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>
/// Tells the language of a text, for routing when a dataset's language is "auto". The script decides first: kana is
/// Japanese, Han Chinese, Hangul Korean, Cyrillic Russian, and so on. Latin text is scored against each language
/// with a stop-word list: its stop words, the character trigrams of those words, and the letters only it uses. A
/// text too short to tell gets the fallback.
/// </summary>
public static class LanguageDetector
{
    /// <summary>The fewest words of Latin text the detector decides on.</summary>
    public const int MinimumWords = 3;

    private static readonly FrozenDictionary<string, FrozenSet<string>> _trigrams = StopWords.Languages.ToFrozenDictionary(
        language => language,
        language => StopWords.For(language).SelectMany(Trigrams).ToFrozenSet(StringComparer.Ordinal),
        StringComparer.Ordinal);

    private static readonly FrozenDictionary<char, string> _distinctive = new Dictionary<char, string>
    {
        ['ä'] = "de",
        ['ö'] = "de",
        ['ü'] = "de",
        ['ß'] = "de",
        ['ñ'] = "es",
        ['¿'] = "es",
        ['¡'] = "es",
        ['ç'] = "fr",
        ['œ'] = "fr",
        ['è'] = "fr",
        ['ê'] = "fr",
        ['à'] = "fr",
        ['ù'] = "fr",
        ['â'] = "fr",
        ['î'] = "fr",
    }.ToFrozenDictionary();

    /// <summary>The language of a text as an ISO 639-1 code, or the fallback when the text does not say.</summary>
    public static string? Detect(string text, string? fallback)
    {
        ArgumentNullException.ThrowIfNull(text);
        var scripts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && Script(rune) is { } script)
            {
                scripts[script] = scripts.GetValueOrDefault(script) + 1;
            }
        }

        if (scripts.Count == 0)
        {
            return fallback;
        }

        if (scripts.ContainsKey("ja"))
        {
            return "ja";
        }

        var dominant = scripts.MaxBy(pair => pair.Value).Key;
        return dominant == "latin" ? Latin(text, fallback) : dominant;
    }

    private static string? Latin(string text, string? fallback)
    {
        var words = Words(text);
        if (words.Count < MinimumWords)
        {
            return fallback;
        }

        var scores = StopWords.Languages.ToDictionary(language => language, _ => 0.0, StringComparer.Ordinal);
        foreach (var word in words)
        {
            var folded = StandardTextAnalyzer.Fold(word);
            var trigrams = Trigrams(folded).ToList();
            foreach (var language in StopWords.Languages)
            {
                if (StopWords.For(language).Contains(folded))
                {
                    scores[language] += 2;
                }

                if (trigrams.Count > 0)
                {
                    scores[language] += (double)trigrams.Count(_trigrams[language].Contains) / trigrams.Count;
                }
            }

            foreach (var character in word)
            {
                if (_distinctive.TryGetValue(char.ToLowerInvariant(character), out var language))
                {
                    scores[language] += 3;
                }
            }
        }

        var ranked = scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        return ranked[0].Value > ranked[1].Value + 1 ? ranked[0].Key : fallback;
    }

    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var character in text.Append(' '))
        {
            if (char.IsLetter(character))
            {
                word.Append(character);
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        return words;
    }

    private static IEnumerable<string> Trigrams(string word)
    {
        var padded = $" {word} ";
        for (var index = 0; index + 3 <= padded.Length; index++)
        {
            yield return padded.Substring(index, 3);
        }
    }

    private static string? Script(Rune rune) => rune.Value switch
    {
        (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F) => "ja",
        (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x2FA1F) => "zh",
        (>= 0xAC00 and <= 0xD7AF) or (>= 0x1100 and <= 0x11FF) => "ko",
        >= 0x0400 and <= 0x04FF => "ru",
        >= 0x0370 and <= 0x03FF => "el",
        >= 0x0590 and <= 0x05FF => "he",
        (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) => "ar",
        >= 0x0900 and <= 0x097F => "hi",
        >= 0x0E00 and <= 0x0E7F => "th",
        < 0x0250 or (>= 0x1E00 and <= 0x1EFF) => "latin",
        _ => null,
    };
}
