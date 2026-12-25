using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Prism.Studio.Infrastructure.Security;

/// <summary>Personal data and secrets by their shape, forked from Prism-RAG's pattern redaction (ORIGIN.md): e-mail addresses, telephone numbers,
/// payment cards (that pass the Luhn check), IBANs (whose check digits hold), IP addresses, national identifiers (US social security numbers, UK
/// national insurance numbers) and credentials.</summary>
public static partial class PiiPatterns
{
    /// <summary>How long one expression may take over one text before the text is masked whole.</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>The kinds, as a guardrail's settings name them.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["email", "phone", "card", "iban", "national-id", "ip", "credentials"];

    private static readonly Dictionary<string, Func<Regex>[]> Sets = new Dictionary<string, Func<Regex>[]>(StringComparer.Ordinal)
    {
        ["email"] = [Email],
        ["phone"] = [Phone],
        ["card"] = [PaymentCard],
        ["iban"] = [Iban],
        ["ip"] = [IpAddress],
        ["national-id"] = [UsSocialSecurityNumber, UkNationalInsuranceNumber],
        ["credentials"] = [Credentials],
    };

    /// <summary>The text with each finding of the kinds replaced by <c>[&lt;kind&gt;]</c>, and the kinds found; a text an expression cannot finish
    /// in time is masked whole.</summary>
    /// <exception cref="ArgumentException">A kind is not one of <see cref="Kinds"/>.</exception>
    public static (string Text, IReadOnlyList<string> Found) Mask(string text, IEnumerable<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(kinds);
        var found = new List<string>();
        foreach (var kind in kinds.Distinct(StringComparer.Ordinal))
        {
            if (!Sets.TryGetValue(kind, out var patterns))
            {
                throw new ArgumentException($"'{kind}' is not a kind of personal data: one of {string.Join(", ", Kinds)}.", nameof(kinds));
            }

            foreach (var pattern in patterns)
            {
                try
                {
                    var hit = false;
                    text = pattern().Replace(text, match =>
                    {
                        if (Keeps(kind, match.Value))
                        {
                            return match.Value;
                        }

                        hit = true;
                        return $"[{kind}]";
                    });
                    if (hit && !found.Contains(kind))
                    {
                        found.Add(kind);
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    return ($"[{kind}]", [kind]);
                }
            }
        }

        return (text, found);
    }

    private static bool Keeps(string kind, string value) => kind switch
    {
        "card" => !PassesLuhn(value),
        "iban" => !IsIban(value),
        _ => false,
    };

    /// <summary>Whether the digits of a text pass the Luhn check of payment card numbers.</summary>
    public static bool PassesLuhn(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var digits = value.Where(char.IsAsciiDigit).Select(character => character - '0').ToArray();
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        for (var index = 0; index < digits.Length; index++)
        {
            var digit = digits[digits.Length - 1 - index];
            if (index % 2 == 1)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
        }

        return sum % 10 == 0;
    }

    /// <summary>Whether a text is an IBAN whose check digits hold (ISO 13616, modulo 97).</summary>
    public static bool IsIban(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var compact = string.Concat(value.Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();
        if (compact.Length is < 15 or > 34)
        {
            return false;
        }

        var rearranged = compact[4..] + compact[..4];
        var numeric = string.Concat(rearranged.Select(character => char.IsAsciiDigit(character) ? character.ToString() : (character - 'A' + 10).ToString(CultureInfo.InvariantCulture)));
        return BigInteger.TryParse(numeric, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number % 97 == 1;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_.+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<![A-Za-z0-9_+])(?:\+\d{1,3}[ .-]?)?(?:\(\d{2,5}\)[ .-]?|\d{2,5}[ .-])\d{3,4}[ .-]?\d{3,4}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Phone();

    [GeneratedRegex(@"(?<!\d)\d(?:[ -]?\d){12,18}(?!\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PaymentCard();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,30}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Iban();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\d.])|(?<![A-Za-z0-9_:])(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}(?![A-Za-z0-9_:])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IpAddress();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?!000|666|9\d\d)\d{3}-(?!00)\d{2}-(?!0000)\d{4}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UsSocialSecurityNumber();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?!BG|GB|KN|NK|NT|TN|ZZ)[A-CEGHJ-PR-TW-Z][A-CEGHJ-NPR-TW-Z] ?\d{2} ?\d{2} ?\d{2} ?[A-D](?![A-Za-z0-9_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UkNationalInsuranceNumber();

    // Secrets by their shape: bearer tokens, JSON web tokens, keys with a vendor's prefix, the suite's tokens, PEM private keys, and a value given
    // to a name that says it is a secret.
    [GeneratedRegex(
        @"(?i:bearer)\s+[A-Za-z0-9._~+/=-]{16,}"
        + @"|(?<![A-Za-z0-9_])eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}"
        + @"|(?<![A-Za-z0-9_])(?:sk|pk|rk)[-_](?:[A-Za-z0-9]+[-_])?[A-Za-z0-9]{20,}"
        + @"|(?<![A-Za-z0-9_])AKIA[0-9A-Z]{16}(?![A-Za-z0-9_])"
        + @"|(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{30,}"
        + @"|(?<![A-Za-z0-9_])xox[baprs]-[A-Za-z0-9-]{10,}"
        + @"|(?<![A-Za-z0-9_])(?:psk|pet)_[A-Za-z0-9_-]{16,}"
        + @"|-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----"
        + @"|(?i:(?<![A-Za-z0-9_])(?:password|passwd|pwd|secret|api[-_]?key|access[-_]?token|client[-_]?secret)(?![A-Za-z0-9_])\s*[:=]\s*)[^\s,;""']{4,}",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex Credentials();
}
