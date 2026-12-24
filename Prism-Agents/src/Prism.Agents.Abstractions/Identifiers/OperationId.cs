using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Prism.Agents;

/// <summary>The identifier of a long-running operation of a tenant's life, such as a deletion or an export, that is recorded so that it can finish
/// after a restart (design 02, section 4.9; design 09, section 5). Generated as a version 7 UUID.</summary>
[JsonConverter(typeof(OperationIdJsonConverter))]
public readonly record struct OperationId
{
    private readonly string? _value;

    /// <summary>Creates an operation id from its text.</summary>
    /// <param name="value">The text.</param>
    /// <exception cref="FormatException">The text is not a valid operation id; the message gives the reason.</exception>
    public OperationId(string value)
    {
        _value = Check(value) is { } reason ? throw new FormatException(reason) : value;
    }

    /// <summary>The text of the identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>Generates a new operation id on a clock: a version 7 UUID.</summary>
    /// <param name="time">The clock.</param>
    /// <returns>The new operation id.</returns>
    public static OperationId New(TimeProvider time) => new(TimeOrderedId.Next(time));

    /// <summary>Parses an operation id.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The operation id.</returns>
    /// <exception cref="FormatException">The text is not a valid operation id; the message gives the reason.</exception>
    public static OperationId Parse(string value) => new(value);

    /// <summary>Parses an operation id, without throwing.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The operation id, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, out OperationId id)
    {
        id = Check(value) is null ? new(value!) : default;
        return id._value is not null;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static string? Check(string? value) => IdentifierRules.CheckHostSupplied(value, "operation id");
}
