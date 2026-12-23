using Prism.Agents.Internal;
using Prism.Agents.Tools;

namespace Prism.Agents.Tenancy;

/// <summary>Which tools a tenant permits (design 09, section 2): an allow-list and the highest risk class. Equal by value.</summary>
public sealed record ToolPolicy
{
    private readonly IReadOnlyList<string>? _allowed;

    /// <summary>The tools the tenant permits, by name; every tool when null.</summary>
    public IReadOnlyList<string>? Allowed { get => _allowed; init => _allowed = value is null ? null : Frozen.List(value); }

    /// <summary>The highest risk class the tenant permits. Default: <see cref="ToolRisk.Destructive"/>, every class, which sets no limit of the
    /// tenant's own: the deployment's applies.</summary>
    public ToolRisk MaxRisk { get; init; } = ToolRisk.Destructive;

    /// <summary>Whether the policy permits a tool.</summary>
    /// <param name="tool">The tool's descriptor.</param>
    /// <returns>Whether the tenant may use it.</returns>
    public bool Permits(ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return tool.Risk <= MaxRisk && (Allowed is null || Allowed.Contains(tool.Name, StringComparer.Ordinal));
    }

    /// <inheritdoc />
    public bool Equals(ToolPolicy? other) =>
        other is not null && MaxRisk == other.MaxRisk
        && (Allowed is null ? other.Allowed is null : other.Allowed is not null && Allowed.SequenceEqual(other.Allowed, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(MaxRisk, Allowed?.Count);
}
