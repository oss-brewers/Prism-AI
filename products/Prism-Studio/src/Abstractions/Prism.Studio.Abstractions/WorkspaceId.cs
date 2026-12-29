using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Prism.Studio;

/// <summary>A workspace: its slug, which is the suite's tenant identifier everywhere (L01, section 1; STU-WSP-4). Lower-case letters and
/// digits in hyphen-separated words, 3 to 40 characters, starting with a letter. <c>default</c> and <c>0</c> are refused, because Prism AI
/// Workflow gives both a meaning of its own.</summary>
[JsonConverter(typeof(WorkspaceIdJsonConverter))]
public readonly partial record struct WorkspaceId
{
    /// <summary>Wraps a slug, which must be valid.</summary>
    /// <exception cref="FormatException">The slug is not a valid workspace identifier.</exception>
    public WorkspaceId(string value)
    {
        if (!IsValid(value))
        {
            throw new FormatException($"'{value}' is not a workspace identifier: 3 to 40 lower-case letters, digits and single hyphens, starting with a letter, and neither 'default' nor '0'.");
        }

        Value = value;
    }

    /// <summary>The slug. Null for <c>default</c>, which identifies nothing.</summary>
    public string Value { get; }

    /// <summary>True for <c>default</c>.</summary>
    public bool IsEmpty => Value is null;

    /// <summary>Whether a text is a valid workspace identifier.</summary>
    public static bool IsValid([NotNullWhen(true)] string? value) =>
        value is { Length: >= 3 and <= 40 } && value != "default" && Pattern().IsMatch(value);

    /// <summary>Reads a workspace identifier; false when the text is not one.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out WorkspaceId id)
    {
        id = IsValid(text) ? new WorkspaceId(text) : default;
        return !id.IsEmpty;
    }

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>Writes a workspace identifier as its slug.</summary>
public sealed class WorkspaceIdJsonConverter : JsonConverter<WorkspaceId>
{
    /// <inheritdoc />
    public override WorkspaceId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        WorkspaceId.TryParse(reader.GetString(), out var id) ? id : throw new JsonException("Expected a workspace identifier.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, WorkspaceId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
