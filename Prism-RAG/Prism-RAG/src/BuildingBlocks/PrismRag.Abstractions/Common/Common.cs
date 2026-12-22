using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace PrismRag.Abstractions.Common;

/// <summary>One thing that is wrong with a configuration or definition, and the field it concerns.</summary>
/// <param name="Field">The field, or an empty string when the problem concerns the whole.</param>
/// <param name="Message">What is wrong, for a person.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ValidationIssue(string Field, string Message);

/// <summary>The result of validating something a plugin was configured with: valid, or a list of what is wrong.</summary>
public sealed record ValidationOutcome
{
    private ValidationOutcome(IReadOnlyList<ValidationIssue> issues) => Issues = issues;

    /// <summary>A valid outcome.</summary>
    public static ValidationOutcome Valid { get; } = new([]);

    /// <summary>What is wrong. Empty when valid.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>True when nothing is wrong.</summary>
    public bool IsValid => Issues.Count == 0;

    /// <summary>An invalid outcome with one or more issues.</summary>
    public static ValidationOutcome Invalid(params ValidationIssue[] issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        return issues.Length == 0
            ? throw new ArgumentException("An invalid outcome needs at least one issue.", nameof(issues))
            : new ValidationOutcome([.. issues]);
    }

    /// <summary>An invalid outcome with one issue.</summary>
    public static ValidationOutcome Invalid(string field, string message) => Invalid(new ValidationIssue(field, message));

    /// <summary>The issues of both outcomes together.</summary>
    public ValidationOutcome Merge(ValidationOutcome other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new ValidationOutcome([.. Issues, .. other.Issues]);
    }
}

/// <summary>
/// A JSON Schema that describes the settings of a plugin, a node or a tool. The web client renders a form
/// from it and the platform validates against it, so a plugin never ships user-interface code.
/// </summary>
public sealed class JsonSchemaDocument
{
    private JsonSchemaDocument(JsonElement root) => Root = root;

    /// <summary>A schema that accepts an object with no properties: the plugin has no settings.</summary>
    public static JsonSchemaDocument Empty { get; } = Parse("""{"type":"object","properties":{}}""");

    /// <summary>The root of the schema.</summary>
    public JsonElement Root { get; }

    /// <summary>Reads a schema from its JSON text.</summary>
    /// <exception cref="ArgumentException">The text is not a JSON object.</exception>
    public static JsonSchemaDocument Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The schema is not valid JSON.", nameof(json), exception);
        }

        return root.ValueKind == JsonValueKind.Object
            ? new JsonSchemaDocument(root)
            : throw new ArgumentException("A JSON Schema must be a JSON object.", nameof(json));
    }

    /// <summary>The schema as JSON text.</summary>
    public override string ToString() => Root.GetRawText();
}
