using System.Text;

namespace PrismRag.Abstractions.Common;

/// <summary>
/// The normal form of a text, as a query and the function <c>text.normalise@1</c> both take it (C4.5): every lone
/// surrogate replaced by U+FFFD, the compatibility composition NFKC (which also folds full-width forms), and one space
/// between words with none at either end. Case is kept.
/// </summary>
public static class TextNormalisation
{
    /// <summary>The text in its normal form.</summary>
    /// <param name="text">The text.</param>
    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Collapse(WellFormed(text).Normalize(NormalizationForm.FormKC));
    }

    // The text with each lone surrogate, which is not Unicode text and cannot be normalised, replaced by U+FFFD.
    private static string WellFormed(string text)
    {
        if (!text.Any(char.IsSurrogate))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                builder.Append(text, index, 2);
                index++;
            }
            else
            {
                builder.Append(char.IsSurrogate(text[index]) ? '\uFFFD' : text[index]);
            }
        }

        return builder.ToString();
    }

    // One space between words, none at either end.
    private static string Collapse(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }
}
