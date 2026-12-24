using Prism.Agents.Internal;

namespace Prism.Agents.Approvals;

/// <summary>A tenant's approval policy (design 08, section 4.5; HIL-10): its rules by subject, kept in the tenant's settings and read through
/// <see cref="IApprovalPolicyOverrides"/>. A change applies to requests raised after it, never to a request already pending, whose terms the
/// journal keeps. It is written with <c>ITenantAdministration.UpdateApprovalPolicyAsync</c>, which needs <c>policy.write</c> and is audited as
/// <c>policy.change</c>. Equal by value.</summary>
public sealed record TenantApprovalPolicy
{
    private readonly IReadOnlyList<TenantApprovalRule> _rules = [];

    /// <summary>The rules, by subject; at most one for each subject.</summary>
    public IReadOnlyList<TenantApprovalRule> Rules { get => _rules; init => _rules = Frozen.List(value); }

    /// <inheritdoc />
    public bool Equals(TenantApprovalPolicy? other) => other is not null && Rules.SequenceEqual(other.Rules);

    /// <inheritdoc />
    public override int GetHashCode() => Rules.Count;
}
