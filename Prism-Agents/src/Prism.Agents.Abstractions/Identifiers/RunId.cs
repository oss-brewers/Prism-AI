using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Prism.Agents;

/// <summary>The identifier of a run (design 01, section 9). One identifier for a run in all three products of the suite: it is the idempotency key of the run host's instance. Generated as a version 7 UUID, so that run ids sort by time, or supplied by the host as up to 64 letters, digits, hyphens and underscores.</summary>
[JsonConverter(typeof(RunIdJsonConverter))]
public readonly record struct RunId : IComparable<RunId>
{
    private readonly string? _value;

    /// <summary>Creates a run id from its text.</summary>
    /// <param name="value">The text.</param>
    /// <exception cref="FormatException">The text is not a valid run id; the message gives the reason.</exception>
    public RunId(string value)
    {
        _value = Check(value) is { } reason ? throw new FormatException(reason) : value;
    }

    /// <summary>The text of the identifier; empty for the default value.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>Generates a new run id on a clock: a version 7 UUID that sorts after every run id that the same clock generated before.</summary>
    /// <param name="time">The clock; the host's <see cref="TimeProvider"/>.</param>
    /// <returns>The new run id.</returns>
    public static RunId New(TimeProvider time) => new(TimeOrderedId.Next(time));

    /// <summary>Parses a run id.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The run id.</returns>
    /// <exception cref="FormatException">The text is not a valid run id; the message gives the reason.</exception>
    public static RunId Parse(string value) => new(value);

    /// <summary>Parses a run id, without throwing.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The run id, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, out RunId id)
    {
        id = Check(value) is null ? new(value!) : default;
        return id._value is not null;
    }

    /// <summary>Compares two run ids by their text, ordinally: generated ones sort in the order they were made.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts before the second.</returns>
    public static bool operator <(RunId left, RunId right) => left.CompareTo(right) < 0;

    /// <summary>Compares two run ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts before or with the second.</returns>
    public static bool operator <=(RunId left, RunId right) => left.CompareTo(right) <= 0;

    /// <summary>Compares two run ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts after the second.</returns>
    public static bool operator >(RunId left, RunId right) => left.CompareTo(right) > 0;

    /// <summary>Compares two run ids by their text, ordinally.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first sorts after or with the second.</returns>
    public static bool operator >=(RunId left, RunId right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public int CompareTo(RunId other) => string.CompareOrdinal(Value, other.Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static string? Check(string? value) => IdentifierRules.CheckHostSupplied(value, "run id");
}
