using System.Collections.Frozen;

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>The stop words of each language the analyser knows, from the embedded lists, folded as tokens are.</summary>
internal static class StopWords
{
    /// <summary>The languages with a list.</summary>
    public static IReadOnlyList<string> Languages { get; } = ["de", "en", "es", "fr"];

    private static readonly FrozenDictionary<string, FrozenSet<string>> _lists = Languages.ToFrozenDictionary(
        language => language,
        language => Resource($"stopwords.{language}.txt").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(StandardTextAnalyzer.Fold).ToFrozenSet(StringComparer.Ordinal),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>The stop words of a language; none for a language without a list.</summary>
    public static FrozenSet<string> For(string? language) => Primary(language) is { } code && _lists.TryGetValue(code, out var words) ? words : FrozenSet<string>.Empty;

    /// <summary>The primary subtag of a language code, such as <c>pt</c> of <c>pt-BR</c>.</summary>
    public static string? Primary(string? language) => string.IsNullOrWhiteSpace(language) ? null : language.Split('-', 2)[0].Trim();

    /// <summary>The text of an embedded resource.</summary>
    public static string Resource(string name)
    {
        var assembly = typeof(StopWords).Assembly;
        using var stream = assembly.GetManifestResourceStream($"PrismRag.Plugins.Analysis.Standard.Resources.{name}")
            ?? throw new InvalidOperationException($"The resource '{name}' is not embedded; the assembly holds {string.Join(", ", assembly.GetManifestResourceNames())}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Light stemmers: a few suffix rules per language, applied to a folded token until none applies, so that a stem
/// stems to itself. They take off inflection (plurals, gender, common verb endings), not derivation, and leave at
/// least three characters.
/// </summary>
internal static class Stemmers
{
    private const int MinimumStem = 3;

    /// <summary>The stemmer of a language; one that changes nothing for a language without rules.</summary>
    public static Func<string, string> For(string? language) => StopWords.Primary(language)?.ToUpperInvariant() switch
    {
        "EN" => token => Fixpoint(token, English),
        "DE" => token => Fixpoint(token, German),
        "FR" => token => Fixpoint(token, French),
        "ES" => token => Fixpoint(token, Spanish),
        _ => token => token,
    };

    private static string Fixpoint(string token, Func<string, string> step)
    {
        if (!token.All(char.IsLetter))
        {
            return token;
        }

        // Every rule shortens the word, so the rules run out.
        var current = token;
        while (step(current) is var next && next != current)
        {
            current = next;
        }

        return current;
    }

    private static string English(string word)
    {
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
        {
            return word[..^3] + "y";
        }

        if (word.EndsWith("sses", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        if (word.Length - 2 >= MinimumStem && word.EndsWith("es", StringComparison.Ordinal)
            && (word[..^2].EndsWith('x', StringComparison.Ordinal) || word[..^2].EndsWith('z', StringComparison.Ordinal) || word[..^2].EndsWith("ch", StringComparison.Ordinal) || word[..^2].EndsWith("sh", StringComparison.Ordinal)))
        {
            return word[..^2];
        }

        if (word.Length > MinimumStem && word.EndsWith('s', StringComparison.Ordinal) && !word.EndsWith("ss", StringComparison.Ordinal) && !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal))
        {
            return word[..^1];
        }

        foreach (var ending in (string[])["ing", "ed"])
        {
            if (word.EndsWith(ending, StringComparison.Ordinal) && word.Length - ending.Length >= MinimumStem && HasVowel(word[..^ending.Length]))
            {
                return Undouble(word[..^ending.Length]);
            }
        }

        return word;
    }

    private static string German(string word)
    {
        if (word.Length > 5 && word.EndsWith("ern", StringComparison.Ordinal))
        {
            return word[..^3];
        }

        foreach (var ending in (string[])["em", "en", "er", "es"])
        {
            if (word.Length > 4 && word.EndsWith(ending, StringComparison.Ordinal))
            {
                return word[..^2];
            }
        }

        if (word.Length > 3 && word.EndsWith('e', StringComparison.Ordinal))
        {
            return word[..^1];
        }

        // An s is an ending only after a letter that can end a German stem: Haus keeps it, Tags loses it.
        if (word.Length > 3 && word.EndsWith('s', StringComparison.Ordinal) && "bdfghklmnrt".Contains(word[^2], StringComparison.Ordinal))
        {
            return word[..^1];
        }

        return word;
    }

    private static string French(string word)
    {
        if (word.Length > 5 && word.EndsWith("aux", StringComparison.Ordinal))
        {
            return word[..^3] + "al";
        }

        if (word.Length > MinimumStem && (word.EndsWith('s', StringComparison.Ordinal) || word.EndsWith('x', StringComparison.Ordinal)))
        {
            return word[..^1];
        }

        if (word.Length > 5 && word.EndsWith("er", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        if (word.Length > 4 && word.EndsWith('e', StringComparison.Ordinal))
        {
            return word[..^1];
        }

        return word;
    }

    private static string Spanish(string word)
    {
        if (word.Length > 4 && word.EndsWith("es", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        if (word.Length > MinimumStem && word.EndsWith('s', StringComparison.Ordinal))
        {
            return word[..^1];
        }

        if (word.Length > 4 && (word.EndsWith('a', StringComparison.Ordinal) || word.EndsWith('o', StringComparison.Ordinal) || word.EndsWith('e', StringComparison.Ordinal)))
        {
            return word[..^1];
        }

        return word;
    }

    private static bool HasVowel(string text) => text.Any(character => character is 'a' or 'e' or 'i' or 'o' or 'u' or 'y');

    // running is run, falling stays fall: a doubled consonant other than l, s or z is undoubled.
    private static string Undouble(string stem) =>
        stem.Length > MinimumStem && stem[^1] == stem[^2] && stem[^1] is not ('l' or 's' or 'z') && !HasVowel(stem[^1].ToString()) ? stem[..^1] : stem;
}
