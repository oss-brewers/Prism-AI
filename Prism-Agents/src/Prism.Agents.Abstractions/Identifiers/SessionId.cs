using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Prism.Agents;

/// <summary>The identifier of a session, the history that successive runs share (design 02, section 1). Generated as a version 7 UUID, or supplied by the host as up to 64 letters, digits, hyphens and underscores.</summary>
[JsonConverter(typeof(SessionIdJsonConverter))]
public readonly record struct SessionId : IComparable<SessionId>
{
    private readonly string? _value;

    /// <summary>Creates a session id from its text.</summary>
    /// <param name="value">The text.</param>
    /// <exception cref="FormatException">The text is not a valid session id; the message gives the reason.</exception>
    public SessionId(string value)
    {
        _value = Check(value) is { } reason ? throw new FormatException(reason) : value;
    }

    /// <summary>The text of the identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>Generates a new session id on a clock: a version 7 UUID that sorts after every session id that the same clock generated before.</summary>
    /// <param name="time">The clock; the host's <see cref="TimeProvider"/>.</param>
    /// <returns>The new session id.</returns>
    public static SessionId New(TimeProvider time) => new(TimeOrderedId.Next(time));

    /// <summary>Parses a session id.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The session id.</returns>
    /// <exception cref="FormatException">The text is not a valid session id; the message gives the reason.</exception>
    public static SessionId Parse(string value) => new(value);

    /// <summary>Parses a session id, without throwing.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The session id, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, out SessionId id)
    {
        id = Check(value) is null ? new(value!) : default;
        return id._value is not null;
    }

    /// <summary>Compares two session ids by their text, ordinally: generated ones sort in the order they were made.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts before the second.</returns>
    public static bool operator <(SessionId left, SessionId right) => left.CompareTo(right) < 0;

    /// <summary>Compares two session ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts before or with the second.</returns>
    public static bool operator <=(SessionId left, SessionId right) => left.CompareTo(right) <= 0;

    /// <summary>Compares two session ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts after the second.</returns>
    public static bool operator >(SessionId left, SessionId right) => left.CompareTo(right) > 0;

    /// <summary>Compares two session ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts after or with the second.</returns>
    public static bool operator >=(SessionId left, SessionId right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public int CompareTo(SessionId other) => string.CompareOrdinal(Value, other.Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static string? Check(string? value) => IdentifierRules.CheckHostSupplied(value, "session id");
}
