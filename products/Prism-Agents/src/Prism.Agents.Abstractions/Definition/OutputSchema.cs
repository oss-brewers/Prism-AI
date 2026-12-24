using System.Text.Json;

namespace Prism.Agents;

/// <summary>The structured output an agent must produce (design 04, section 9.1; AGT-7): a JSON schema, its name, and how it is asked for.
/// Equal by value: the schema is compared as JSON.</summary>
public sealed record OutputSchema
{
    /// <summary>The name of the output, such as the type it was derived from.</summary>
    public required string Name { get; init; }

    /// <summary>The JSON schema the final answer must match.</summary>
    public required JsonElement Schema { get; init; }

    /// <summary>How the output is asked for. Default: <see cref="OutputMode.Native"/>.</summary>
    public OutputMode Mode { get; init; } = OutputMode.Native;

    /// <inheritdoc />
    public bool Equals(OutputSchema? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && JsonElement.DeepEquals(Schema, other.Schema) && Mode == other.Mode;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Mode);
}
