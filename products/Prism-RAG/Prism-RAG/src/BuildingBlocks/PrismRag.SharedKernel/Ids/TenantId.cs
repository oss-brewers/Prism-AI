using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>
/// A tenant (L01, section 1; C6.1): an opaque string the host chooses, 1 to 64 characters of <c>[A-Za-z0-9._-]</c>, compared
/// ordinally. Prism-RAG gives no meaning to its content and never parses it. It replaces the workspace's Guid: a tenant
/// that was a workspace is that Guid's text, as the migration writes it.
/// </summary>
[JsonConverter(typeof(TenantIdJsonConverter))]
public readonly record struct TenantId : IComparable<TenantId>
{
    /// <summary>The longest identifier.</summary>
    public const int MaximumLength = 64;

    private readonly string? _value;

    /// <summary>A tenant of the identifier given.</summary>
    /// <exception cref="ArgumentException">The identifier is not 1 to 64 characters of <c>[A-Za-z0-9._-]</c>.</exception>
    public TenantId(string value)
    {
        if (!IsValid(value))
        {
            throw new ArgumentException($"A tenant is 1 to {MaximumLength} characters of letters, digits, '.', '_' and '-', not '{value}'.", nameof(value));
        }

        _value = value;
    }

    /// <summary>The identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>Whether this is the default value, which names no tenant.</summary>
    public bool IsEmpty => _value is null;

    /// <summary>A new tenant with a random identifier, for tests and for a host that lets Prism-RAG choose.</summary>
    public static TenantId New() => new($"t-{IdFactory.System.NewGuid():N}");

    /// <summary>A new tenant with a random identifier from the factory given.</summary>
    public static TenantId New(IdFactory factory) => new($"t-{(factory ?? throw new ArgumentNullException(nameof(factory))).NewGuid():N}");

    /// <summary>The tenant that a workspace of this Guid became: the Guid's text, as <c>uuid::text</c> writes it.</summary>
    public static TenantId FromGuid(Guid value) => new(value.ToString("D"));

    /// <summary>The tenant of a valid identifier.</summary>
    /// <exception cref="FormatException">The text is not a valid identifier.</exception>
    public static TenantId Parse(string text) => TryParse(text, out var tenant) ? tenant : throw new FormatException($"'{text}' is not a tenant: 1 to {MaximumLength} characters of letters, digits, '.', '_' and '-'.");

    /// <summary>The tenant of the text, when it is a valid identifier.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out TenantId tenant)
    {
        tenant = IsValid(text) ? new TenantId(text!) : default;
        return !tenant.IsEmpty;
    }

    /// <summary>Whether the text is a valid identifier.</summary>
    public static bool IsValid([NotNullWhen(true)] string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaximumLength)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public bool Equals(TenantId other) => string.Equals(_value, other._value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    /// <inheritdoc />
    public int CompareTo(TenantId other) => string.CompareOrdinal(_value, other._value);

    /// <summary>Whether the first is ordered before the second.</summary>
    public static bool operator <(TenantId left, TenantId right) => left.CompareTo(right) < 0;

    /// <summary>Whether the first is ordered after the second.</summary>
    public static bool operator >(TenantId left, TenantId right) => left.CompareTo(right) > 0;

    /// <summary>Whether the first is ordered before or with the second.</summary>
    public static bool operator <=(TenantId left, TenantId right) => left.CompareTo(right) <= 0;

    /// <summary>Whether the first is ordered after or with the second.</summary>
    public static bool operator >=(TenantId left, TenantId right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>A tenant as a JSON string, and as a property name.</summary>
public sealed class TenantIdJsonConverter : JsonConverter<TenantId>
{
    /// <inheritdoc />
    public override TenantId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && TenantId.TryParse(reader.GetString(), out var tenant) ? tenant : throw Invalid();

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TenantId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }

    /// <inheritdoc />
    public override TenantId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TenantId.TryParse(reader.GetString(), out var tenant) ? tenant : throw Invalid();

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TenantId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WritePropertyName(value.Value);
    }

    private static JsonException Invalid() => new($"Expected a tenant: 1 to {TenantId.MaximumLength} characters of letters, digits, '.', '_' and '-'.");
}
