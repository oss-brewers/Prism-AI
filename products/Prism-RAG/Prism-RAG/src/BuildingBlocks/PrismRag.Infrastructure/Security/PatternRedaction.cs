using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Security;

namespace PrismRag.Infrastructure.Security;

/// <summary>
/// The redaction hook (NFR-PRIV-005, design document 07, section 7.2), under <c>Prism:Rag:Redaction</c>: off by default; once
/// on, the configured patterns are masked in what is sent to a model and, unless switched off, in what is logged.
/// </summary>
public sealed class RedactionOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string Section = "Prism:Rag:Redaction";

    /// <summary>Whether the redactor is on. Off by default: nothing is masked.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The built-in pattern sets to apply, by name (<see cref="PatternRedactor.SetNames"/>); when none is named, the
    /// default sets: <c>email</c>, <c>payment-card</c>, <c>iban</c> and <c>credentials</c>.
    /// </summary>
    public IList<string> PatternSets { get; } = [];

    /// <summary>Patterns of the deployment's own, as .NET regular expressions by name; a match is masked as <c>[REDACTED:name]</c>.</summary>
    public IDictionary<string, string> Patterns { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Whether log entries are redacted too, besides what is sent to a model.</summary>
    public bool RedactLogs { get; set; } = true;
}

/// <summary>
/// The reference redactor (NFR-PRIV-005, WP-9.10): regular expressions in named sets, each match replaced by
/// <c>[REDACTED:&lt;set&gt;]</c>. Payment card numbers pass the Luhn check and IBANs their checksum before they are masked,
/// so that an ordinary number is left alone. Every expression has a time limit, so that no text can hold the redactor up.
/// </summary>
public sealed partial class PatternRedactor : IRedactor
{
    /// <summary>How long one expression may take over one text before the text is masked whole.</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>The sets applied when none is named.</summary>
    public static readonly IReadOnlyList<string> DefaultSets = ["email", "payment-card", "iban", "credentials"];

    private static readonly IReadOnlyDictionary<string, Func<Regex>> _sets = new Dictionary<string, Func<Regex>>(StringComparer.Ordinal)
    {
        ["email"] = Email,
        ["phone"] = Phone,
        ["payment-card"] = PaymentCard,
        ["iban"] = Iban,
        ["ip-address"] = IpAddress,
        ["us-ssn"] = UsSocialSecurityNumber,
        ["uk-nino"] = UkNationalInsuranceNumber,
        ["credentials"] = Credentials,
    };

    private readonly IReadOnlyList<(string Name, Regex Pattern)> _patterns;

    /// <summary>Creates the redactor of the options.</summary>
    /// <exception cref="ArgumentException">A set is unknown or a pattern is not a regular expression, naming it.</exception>
    public PatternRedactor(RedactionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Problems(options) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(' ', problems), nameof(options));
        }

        IEnumerable<string> sets = options.PatternSets.Count > 0 ? options.PatternSets : DefaultSets;
        _patterns =
        [
            .. sets.Distinct(StringComparer.Ordinal).Select(name => (name, _sets[name]())),
            .. options.Patterns.Select(pattern => (pattern.Key, new Regex(pattern.Value, RegexOptions.CultureInvariant, MatchTimeout))),
        ];
    }

    /// <summary>The names of the built-in pattern sets.</summary>
    public static IReadOnlyCollection<string> SetNames => [.. _sets.Keys];

    /// <summary>What is wrong with the options, each naming its key; none when they are valid.</summary>
    public static IReadOnlyList<string> Problems(RedactionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = new List<string>();
        foreach (var name in options.PatternSets.Where(name => !_sets.ContainsKey(name)))
        {
            problems.Add($"{RedactionOptions.Section}:{nameof(RedactionOptions.PatternSets)} names '{name}', which is not one of {string.Join(", ", _sets.Keys)}.");
        }

        foreach (var (name, pattern) in options.Patterns)
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException exception)
            {
                problems.Add($"{RedactionOptions.Section}:{nameof(RedactionOptions.Patterns)}:{name} is not a regular expression: {exception.Message}");
            }
        }

        return problems;
    }

    /// <inheritdoc />
    public string Redact(string text, RedactionContext context)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (var (name, pattern) in _patterns)
        {
            try
            {
                text = pattern.Replace(text, match => Keeps(name, match.Value) ? match.Value : $"[REDACTED:{name}]");
            }
            catch (RegexMatchTimeoutException)
            {
                // A text the expression cannot finish with is not sent as it is.
                return $"[REDACTED:{name}]";
            }
        }

        return text;
    }

    // A match the set's own check says is not what it looks like: a number that fails the Luhn check, an IBAN its checksum.
    private static bool Keeps(string set, string value) => set switch
    {
        "payment-card" => !PassesLuhn(value),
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

    // Secrets by their shape: bearer tokens, JSON web tokens, keys with a vendor's prefix, this platform's API keys, PEM
    // private keys, and a value given to a name that says it is a secret.
    [GeneratedRegex(
        @"(?i:bearer)\s+[A-Za-z0-9._~+/=-]{16,}"
        + @"|(?<![A-Za-z0-9_])eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}"
        + @"|(?<![A-Za-z0-9_])(?:sk|pk|rk)[-_](?:[A-Za-z0-9]+[-_])?[A-Za-z0-9]{20,}"
        + @"|(?<![A-Za-z0-9_])AKIA[0-9A-Z]{16}(?![A-Za-z0-9_])"
        + @"|(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{30,}"
        + @"|(?<![A-Za-z0-9_])xox[baprs]-[A-Za-z0-9-]{10,}"
        + @"|(?<![A-Za-z0-9_])(?:prismrag|prk)_[A-Za-z0-9]+_[A-Za-z0-9_-]{16,}"
        + @"|-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----"
        + @"|(?i:(?<![A-Za-z0-9_])(?:password|passwd|pwd|secret|api[-_]?key|access[-_]?token|client[-_]?secret)(?![A-Za-z0-9_])\s*[:=]\s*)[^\s,;""']{4,}",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex Credentials();
}

/// <summary>Registers the reference redactor when the configuration turns it on.</summary>
public static class RedactionServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PatternRedactor"/> as the deployment's <see cref="IRedactor"/> when <c>Prism:Rag:Redaction:Enabled</c>
    /// is true; a set or a pattern that is wrong stops the host at start-up, naming its key. A redactor a test or a plugin
    /// registered before stays.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are wrong.</exception>
    public static IServiceCollection AddPrismRagRedaction(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new RedactionOptions();
        configuration.GetSection(RedactionOptions.Section).Bind(options);
        if (!options.Enabled)
        {
            return services;
        }

        if (PatternRedactor.Problems(options) is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(string.Join(' ', problems));
        }

        services.AddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRedactor, PatternRedactor>(_ => new PatternRedactor(options)));
        return services;
    }
}
