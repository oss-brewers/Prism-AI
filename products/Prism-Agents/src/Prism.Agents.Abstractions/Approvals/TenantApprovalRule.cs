using Prism.Agents.Internal;

namespace Prism.Agents.Approvals;

/// <summary>What a tenant's approval policy says of one subject (design 08, section 4.5; HIL-10): require approval for a tool or a risk class
/// that the author left autonomous, or leave it autonomous where no locked rule covers it, with the approvers, the quorum and the expiry it sets.
/// A tenant may tighten any rule and never relax one that the deployment or the author locked. Equal by value.</summary>
public sealed record TenantApprovalRule
{
    private readonly IReadOnlyList<string> _assignees = [];

    /// <summary>The subject: <c>tool:&lt;name&gt;</c>, or <c>risk:&lt;class&gt;</c> (<c>read_only</c>, <c>state_changing</c>,
    /// <c>destructive</c>). A rule for a tool by name wins over one for its class.</summary>
    public required string Subject { get; init; }

    /// <summary>What the tenant asks. Default: approval.</summary>
    public ApprovalOverrideMode Mode { get; init; } = ApprovalOverrideMode.RequireApproval;

    /// <summary>Who may approve: principals or <c>group:&lt;role&gt;</c>. They replace the author's where the author's rule is not locked; the
    /// author's stand when empty. A rule that requires approval where no other rule does must name at least one.</summary>
    public IReadOnlyList<string> Assignees { get => _assignees; init => _assignees = Frozen.List(value); }

    /// <summary>A quorum; the higher of this and the author's applies.</summary>
    public int? RequiredApprovers { get; init; }

    /// <summary>An expiry; the shorter of this and the author's applies, and it replaces the author's where that rule is not locked.</summary>
    public TimeSpan? ExpiresAfter { get; init; }

    /// <inheritdoc />
    public bool Equals(TenantApprovalRule? other) =>
        other is not null && string.Equals(Subject, other.Subject, StringComparison.Ordinal) && Mode == other.Mode && RequiredApprovers == other.RequiredApprovers
        && ExpiresAfter == other.ExpiresAfter && Assignees.SequenceEqual(other.Assignees, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Subject, Mode, RequiredApprovers, ExpiresAfter, Assignees.Count);
}
