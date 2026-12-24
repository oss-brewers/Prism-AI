using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.ML.Tokenizers;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Contracts;

namespace PrismRag.Infrastructure.Text;

/// <summary>What the counters share: the framing of a request's messages and the splitting of a text into ranges.</summary>
public abstract class TokenCounterBase : ITokenCounter
{
    /// <summary>The tokens each message's framing takes: its role and its delimiters.</summary>
    public const int PerMessage = 4;

    /// <summary>The tokens that prime the reply of a request.</summary>
    public const int PerRequest = 3;

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public abstract bool IsApproximate { get; }

    /// <inheritdoc />
    public abstract int Count(string text);

    /// <inheritdoc />
    public int Count(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.Sum(message => Count(message.Text) + PerMessage) + PerRequest;
    }

    /// <inheritdoc />
    public string Truncate(string text, int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(maxTokens);
        return text[..PrefixLength(text, maxTokens)];
    }

    /// <inheritdoc />
    public IReadOnlyList<Range> Split(string text, int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        var ranges = new List<Range>();
        var start = 0;
        while (start < text.Length)
        {
            var length = PrefixLength(text[start..], maxTokens);
            if (length == 0)
            {
                // One character is more tokens than the limit: it goes alone, so that the ranges still cover the text.
                length = char.IsHighSurrogate(text[start]) && start + 1 < text.Length && char.IsLowSurrogate(text[start + 1]) ? 2 : 1;
            }

            ranges.Add(new Range(start, start + length));
            start += length;
        }

        return ranges;
    }

    /// <summary>How many characters from the start hold no more than the tokens, never ending inside a surrogate pair.</summary>
    protected abstract int PrefixLength(string text, int maxTokens);

    /// <summary>A length shortened, when it would end between the two halves of a surrogate pair.</summary>
    protected static int WholeCharacters(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        return length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length]) ? length - 1 : length;
    }
}

/// <summary>An exact counter over a tiktoken encoding of <c>Microsoft.ML.Tokenizers</c>, such as <c>cl100k_base</c> or <c>o200k_base</c>.</summary>
public sealed class TiktokenTokenCounter : TokenCounterBase
{
    private readonly Tokenizer _tokenizer;

    /// <summary>A counter for the named encoding.</summary>
    public TiktokenTokenCounter(string encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encoding);
        Name = encoding;
        _tokenizer = TiktokenTokenizer.CreateForEncoding(encoding);
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override bool IsApproximate => false;

    /// <inheritdoc />
    public override int Count(string text) => string.IsNullOrEmpty(text) ? 0 : _tokenizer.CountTokens(text);

    /// <inheritdoc />
    protected override int PrefixLength(string text, int maxTokens)
    {
        if (text.Length == 0 || maxTokens == 0)
        {
            return 0;
        }

        var length = WholeCharacters(text, _tokenizer.GetIndexByTokenCount(text, maxTokens, out _, out _));

        // A token boundary can fall inside a character's bytes; step back until the start really fits.
        while (length > 0 && Count(text[..length]) > maxTokens)
        {
            length = WholeCharacters(text, length - 1);
        }

        return length;
    }
}

/// <summary>
/// A cautious estimate for a model whose tokenizer is not known. It counts a token for every three ASCII letters of a
/// word and every three digits of a number, one for each ASCII punctuation mark or symbol, one for each space or line
/// break that a following letter does not absorb, one for each other letter of the Latin, Greek, Cyrillic, Arabic or
/// Hebrew scripts, two for each character of CJK and of other scripts and for each other symbol, and three for a
/// character outside the basic plane, such as an emoji. It is meant to count more tokens than real tokenizers do, never
/// fewer, and it says that it is approximate, so that its callers keep a wider margin.
/// </summary>
public sealed class FallbackTokenCounter : TokenCounterBase
{
    /// <summary>The counter; it holds no state.</summary>
    public static FallbackTokenCounter Instance { get; } = new();

    /// <inheritdoc />
    public override string Name => "fallback";

    /// <inheritdoc />
    public override bool IsApproximate => true;

    /// <inheritdoc />
    public override int Count(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var tally = new Tally();
        foreach (var rune in text.EnumerateRunes())
        {
            tally.Add(rune);
        }

        return tally.Total;
    }

    /// <inheritdoc />
    protected override int PrefixLength(string text, int maxTokens)
    {
        var tally = new Tally();
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            tally.Add(rune);
            if (tally.Total > maxTokens)
            {
                break;
            }

            length += rune.Utf16SequenceLength;
        }

        return length;
    }

    /// <summary>A running count. Runs of letters, digits and white space are settled as they end; until then they count as if they ended now.</summary>
    private struct Tally
    {
        private int _settled;
        private int _letters;
        private int _digits;
        private int _spaces;

        public readonly int Total => _settled + Thirds(_letters) + Thirds(_digits) + _spaces;

        public void Add(Rune rune)
        {
            if (Rune.IsWhiteSpace(rune))
            {
                SettleWords();
                if (rune.Value == ' ')
                {
                    _spaces++;
                }
                else
                {
                    // A line break or a tab is a token of its own; only a plain space joins the word after it.
                    _settled += _spaces + 1;
                    _spaces = 0;
                }

                return;
            }

            var letter = rune.IsAscii && Rune.IsLetter(rune);

            // A space before a word is part of the word's first token.
            _settled += letter && _spaces > 0 ? _spaces - 1 : _spaces;
            _spaces = 0;
            if (letter)
            {
                _settled += Thirds(_digits);
                _digits = 0;
                _letters++;
                return;
            }

            if (rune.IsAscii && Rune.IsDigit(rune))
            {
                _settled += Thirds(_letters);
                _letters = 0;
                _digits++;
                return;
            }

            SettleWords();
            _settled += Cost(rune);
        }

        private static int Thirds(int count) => (count + 2) / 3;

        private static int Cost(Rune rune)
        {
            if (rune.Utf16SequenceLength == 2)
            {
                return 3;
            }

            if (rune.IsAscii)
            {
                return 1;
            }

            // Letters and marks of the alphabetic scripts that real tokenizers merge least poorly: Latin, Greek, Cyrillic, Hebrew, Arabic.
            return rune.Value <= 0x06FF && (Rune.IsLetter(rune) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(rune.Value) == System.Globalization.UnicodeCategory.NonSpacingMark) ? 1 : 2;
        }

        private void SettleWords()
        {
            _settled += Thirds(_letters) + Thirds(_digits);
            _letters = 0;
            _digits = 0;
        }
    }
}

/// <summary>Chooses a counter by a model's tokenizer id: <c>cl100k_base</c> or <c>o200k_base</c> (with or without <c>_base</c>), else the fallback.</summary>
public sealed class TokenCounterProvider : ITokenCounterProvider
{
    private readonly Lazy<TiktokenTokenCounter> _cl100k = new(() => new TiktokenTokenCounter("cl100k_base"));
    private readonly Lazy<TiktokenTokenCounter> _o200k = new(() => new TiktokenTokenCounter("o200k_base"));

    /// <inheritdoc />
    public ITokenCounter For(ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.TokenizerId?.Trim().ToUpperInvariant() switch
        {
            "CL100K_BASE" or "CL100K" => _cl100k.Value,
            "O200K_BASE" or "O200K" => _o200k.Value,
            _ => FallbackTokenCounter.Instance,
        };
    }
}
