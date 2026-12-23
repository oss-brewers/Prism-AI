using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Prism.Agents;

/// <summary>The identifier of a person or a service on whose behalf a run acts, as the host's authentication names it: at most 256 characters, with no control characters.</summary>
[JsonConverter(typeof(UserIdJsonConverter))]
public readonly record struct UserId
{
    private readonly string? _value;

    /// <summary>Creates a user id from its text.</summary>
    /// <param name="value">The text.</param>
    /// <exception cref="FormatException">The text is not a valid user id; the message gives the reason.</exception>
    public UserId(string value)
    {
        _value = Check(value) is { } reason ? throw new FormatException(reason) : value;
    }

    /// <summary>The text of the identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>Parses a user id.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The user id.</returns>
    /// <exception cref="FormatException">The text is not a valid user id; the message gives the reason.</exception>
    public static UserId Parse(string value) => new(value);

    /// <summary>Parses a user id, without throwing.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The user id, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, out UserId id)
    {
        id = Check(value) is null ? new(value!) : default;
        return id._value is not null;
    }

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static string? Check(string? value) => IdentifierRules.CheckUser(value);
}
