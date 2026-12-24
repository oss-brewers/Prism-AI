using Prism.Agents.Internal;

namespace Prism.Agents.Approvals;

/// <summary>Who may decide an approval and how (design 08, sections 4.1, 4.3 and 4.4; HIL-5, HIL-7, HIL-8): the assignees, how many of them
/// must approve, how long the request waits and what happens then, who is added when it waits too long, whether an approver may edit the
/// arguments, and whether the user the run acts for is kept from deciding. It holds no content. Equal by value.</summary>
public sealed record ApproverRules
{
    private readonly IReadOnlyList<string> _assignees = [];
    private readonly IReadOnlyList<string> _escalation = [];

    /// <summary>Who may decide: principals such as <c>user:ana</c>, or <c>group:&lt;name&gt;</c> for every holder of a group. Never empty.</summary>
    public required IReadOnlyList<string> Assignees { get => _assignees; init => _assignees = Frozen.List(value); }

    /// <summary>How many distinct assignees must approve (the quorum). One rejection rejects. Default: one.</summary>
    public int RequiredApprovers { get; init; } = 1;

    /// <summary>How long the request waits for a decision; the deployment's default when null.</summary>
    public TimeSpan? ExpiresAfter { get; init; }

    /// <summary>What happens when nobody decides in time. Default: <see cref="ApprovalExpiryAction.Reject"/>.</summary>
    public ApprovalExpiryAction OnExpiry { get; init; }

    /// <summary>Who joins the assignees when the request first expires; the request then waits once more for as long again. None by default.</summary>
    public IReadOnlyList<string> EscalationAssignees { get => _escalation; init => _escalation = Frozen.List(value); }

    /// <summary>Whether an approver may edit the arguments the call runs with.</summary>
    public bool AllowEdit { get; init; }

    /// <summary>Whether the user the run acts for is refused as an approver (segregation of duties).</summary>
    public bool SeparateFromRequester { get; init; }

    /// <inheritdoc />
    public bool Equals(ApproverRules? other) =>
        other is not null && Assignees.SequenceEqual(other.Assignees, StringComparer.Ordinal) && RequiredApprovers == other.RequiredApprovers
        && ExpiresAfter == other.ExpiresAfter && OnExpiry == other.OnExpiry && EscalationAssignees.SequenceEqual(other.EscalationAssignees, StringComparer.Ordinal)
        && AllowEdit == other.AllowEdit && SeparateFromRequester == other.SeparateFromRequester;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Assignees.Count, RequiredApprovers, ExpiresAfter, OnExpiry, AllowEdit, SeparateFromRequester);
}
