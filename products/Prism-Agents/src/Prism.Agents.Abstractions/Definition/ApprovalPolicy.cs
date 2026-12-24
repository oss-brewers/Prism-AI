using Prism.Agents.Internal;

namespace Prism.Agents;

/// <summary>The approval rules of an agent (design 04, section 2). Equal by value.</summary>
public sealed record ApprovalPolicy
{
    private readonly IReadOnlyList<ApprovalRule> _rules = [];

    /// <summary>No rule: no call of the agent needs approval.</summary>
    public static ApprovalPolicy None { get; } = new();

    /// <summary>The rules, in the order they were added.</summary>
    public IReadOnlyList<ApprovalRule> Rules { get => _rules; init => _rules = Frozen.List(value); }

    /// <inheritdoc />
    public bool Equals(ApprovalPolicy? other) => other is not null && Rules.SequenceEqual(other.Rules);

    /// <inheritdoc />
    public override int GetHashCode() => Rules.Count;
}
