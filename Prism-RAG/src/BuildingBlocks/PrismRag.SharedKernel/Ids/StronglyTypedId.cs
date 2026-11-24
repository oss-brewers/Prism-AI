using System.Buffers;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The behaviour that every strongly typed id shares: creation, formatting and parsing.</summary>
public static class StronglyTypedId
{
    private const char Separator = '_';
    private const int HexLength = 32;

    private static readonly SearchValues<char> _lowerCaseHexDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>A new id from the given factory, or from the system clock when none is given.</summary>
    public static TId New<TId>(IdFactory? factory = null)
        where TId : struct, IStronglyTypedId<TId> =>
        TId.FromGuid((factory ?? IdFactory.System).NewGuid());

    /// <summary>The text form: prefix, underscore, 32 lower-case hexadecimal digits.</summary>
    public static string Format<TId>(TId id)
        where TId : struct, IStronglyTypedId<TId> =>
        string.Concat(TId.Prefix, "_", id.Value.ToString("N"));

    /// <summary>
    /// Reads an id from its text form. Only the canonical form is accepted: the right prefix, lower-case
    /// digits, and a value other than all zeros.
    /// </summary>
    public static bool TryParse<TId>(string? text, out TId id)
        where TId : struct, IStronglyTypedId<TId>
    {
        id = default;
        if (text is null)
        {
            return false;
        }

        var prefix = TId.Prefix;
        if (text.Length != prefix.Length + 1 + HexLength
            || !text.StartsWith(prefix, StringComparison.Ordinal)
            || text[prefix.Length] != Separator)
        {
            return false;
        }

        var digits = text.AsSpan(prefix.Length + 1);
        if (digits.ContainsAnyExcept(_lowerCaseHexDigits)
            || !Guid.TryParseExact(digits, "N", out var value)
            || value == Guid.Empty)
        {
            return false;
        }

        id = TId.FromGuid(value);
        return true;
    }

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static TId Parse<TId>(string text)
        where TId : struct, IStronglyTypedId<TId> =>
        TryParse(text, out TId id)
            ? id
            : throw new FormatException(
                $"'{text}' is not a valid {typeof(TId).Name}: expected '{TId.Prefix}_' followed by 32 lower-case hexadecimal digits.");
}
