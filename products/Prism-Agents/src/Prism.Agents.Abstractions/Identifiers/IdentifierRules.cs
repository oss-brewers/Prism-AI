using System.Globalization;

namespace Prism.Agents;

/// <summary>The formats of identifiers (design 01, section 9; design 02, section 2; design 09, section 1).</summary>
internal static class IdentifierRules
{
    public const int MaxHostSuppliedLength = 64;
    public const int MaxTenantLength = 128;
    public const int MaxUserLength = 256;

    /// <summary>A run or session id: generated as a version 7 UUID, or supplied by the host as up to 64 letters, digits, hyphens and underscores.</summary>
    public static string? CheckHostSupplied(string? value, string kind)
    {
        if (string.IsNullOrEmpty(value))
        {
            return $"A {kind} is not empty.";
        }

        if (value.Length > MaxHostSuppliedLength)
        {
            return $"A {kind} has at most {MaxHostSuppliedLength} characters; this one has {value.Length}.";
        }

        var bad = value.FirstOrDefault(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        return bad == default ? null : $"A {kind} has only letters, digits, hyphens and underscores; '{Describe(bad)}' is not allowed.";
    }

    /// <summary>A tenant id: at most 128 letters, digits, hyphens, underscores and dots.</summary>
    public static string? CheckTenant(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "A tenant id is not empty.";
        }

        if (value.Length > MaxTenantLength)
        {
            return $"A tenant id has at most {MaxTenantLength} characters; this one has {value.Length}.";
        }

        var bad = value.FirstOrDefault(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
        return bad == default ? null : $"A tenant id has only letters, digits, hyphens, underscores and dots; '{Describe(bad)}' is not allowed.";
    }

    /// <summary>A user id: the host's subject for a person or a service, at most 256 characters, no control characters, not blank.</summary>
    public static string? CheckUser(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "A user id is not empty or blank.";
        }

        if (value.Length > MaxUserLength)
        {
            return $"A user id has at most {MaxUserLength} characters; this one has {value.Length}.";
        }

        return value.Any(char.IsControl) ? "A user id has no control characters." : null;
    }

    /// <summary>A file id: a UUID in its 36-character, lower-case form, as the application generates it.</summary>
    public static string? CheckUuid(string? value, string kind)
    {
        if (string.IsNullOrEmpty(value))
        {
            return $"A {kind} is not empty.";
        }

        return Guid.TryParseExact(value, "D", out var guid) && string.Equals(guid.ToString("D"), value, StringComparison.Ordinal)
            ? null
            : $"A {kind} is a UUID in its 36-character lower-case form, such as 0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f; '{Shorten(value)}' is not.";
    }

    private static string Describe(char c) => char.IsControl(c) || char.IsWhiteSpace(c) ? $"U+{(int)c:X4}" : c.ToString(CultureInfo.InvariantCulture);

    private static string Shorten(string value) => value.Length > 40 ? value[..40] + "…" : value;
}
