using Prism.Agents.Internal;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>A rule that a call needs a person's approval before it runs (design 04, section 2; design 08, section 4): the tools it covers, by
/// name or by a lowest risk class, and who may approve. The rule's declarative part is hashed into the agent's version. Equal by value.</summary>
public sealed record ApprovalRule
{
    private readonly IReadOnlyList<string> _tools = [];
    private readonly IReadOnlyList<string> _approvers = [];

    /// <summary>The tools the rule covers, by name.</summary>
    public IReadOnlyList<string> Tools { get => _tools; init => _tools = Frozen.List(value); }

    /// <summary>The lowest risk class the rule covers: every tool of this class or above; none when null.</summary>
    public ToolRisk? MinimumRisk { get; init; }

    /// <summary>Who may approve, such as <c>group:support-leads</c> or <c>user:ana</c>. At least one.</summary>
    public IReadOnlyList<string> Approvers { get => _approvers; init => _approvers = Frozen.List(value); }

    /// <summary>How long a request waits for a decision; the deployment's default when null.</summary>
    public TimeSpan? Expiry { get; init; }

    /// <summary>Whether the rule covers a tool.</summary>
    /// <param name="tool">The tool's descriptor.</param>
    /// <returns>Whether a call of the tool needs approval under this rule.</returns>
    public bool Covers(ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return Tools.Contains(tool.Name, StringComparer.Ordinal) || (MinimumRisk is { } risk && tool.Risk >= risk);
    }

    /// <inheritdoc />
    public bool Equals(ApprovalRule? other) =>
        other is not null && Tools.SequenceEqual(other.Tools, StringComparer.Ordinal) && MinimumRisk == other.MinimumRisk
        && Approvers.SequenceEqual(other.Approvers, StringComparer.Ordinal) && Expiry == other.Expiry;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Tools.Count, MinimumRisk, Approvers.Count, Expiry);
}
