using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Prism.Agents.Tenancy;

/// <summary>The identifier of a tenant, an isolated customer of the host (design 09, section 1; TEN-1): at most 128 letters, digits, hyphens, underscores and dots. The host supplies it; in the Prism AI suite it is the Prism-RAG workspace id.</summary>
[JsonConverter(typeof(TenantIdJsonConverter))]
public readonly record struct TenantId
{
    private readonly string? _value;

    /// <summary>Creates a tenant id from its text.</summary>
    /// <param name="value">The text.</param>
    /// <exception cref="FormatException">The text is not a valid tenant id; the message gives the reason.</exception>
    public TenantId(string value)
    {
        _value = Check(value) is { } reason ? throw new FormatException(reason) : value;
    }

    /// <summary>The tenant of a single-tenant host, <c>default</c> (design 09, section 1).</summary>
    public static TenantId Default { get; } = new("default");

    /// <summary>The reserved tenant <c>$system</c>, under which the operations that belong to no tenant are audited, in a chain of their own
    /// (design 09, section 8.2), such as a call whose tenant could not be resolved. No resolver can answer it: <see cref="Parse"/> and
    /// <see cref="TryParse"/> refuse its text.</summary>
    public static TenantId System { get; } = new(SystemText, reserved: true);

    /// <summary>The text of the identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    private const string SystemText = "$system";

    private TenantId(string value, bool reserved)
    {
        _ = reserved;
        _value = value;
    }

    /// <summary>Parses a tenant id.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The tenant id.</returns>
    /// <exception cref="FormatException">The text is not a valid tenant id; the message gives the reason.</exception>
    public static TenantId Parse(string value) => new(value);

    /// <summary>Parses a tenant id, without throwing.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The tenant id, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, out TenantId id)
    {
        id = Check(value) is null ? new(value!) : default;
        return id._value is not null;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static string? Check(string? value) => IdentifierRules.CheckTenant(value);
}
