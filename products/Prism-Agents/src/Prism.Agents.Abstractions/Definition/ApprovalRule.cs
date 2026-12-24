using Prism.Agents.Approvals;
using Prism.Agents.Internal;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>A rule that a call needs a person's approval before it runs (design 04, section 2; design 08, section 4.1; HIL-1): the calls it
/// covers, by tool name, by a lowest risk class, by origin and by a predicate on the arguments, and who may approve and how. The rule's
/// declarative part is hashed into the agent's version; the predicate is code and is not. Equal by value, the predicate by reference.</summary>
public sealed record ApprovalRule
{
    private readonly IReadOnlyList<string> _tools = [];
    private readonly IReadOnlyList<string> _approvers = [];
    private readonly IReadOnlyList<string> _escalation = [];
    private readonly IReadOnlyList<ToolCallOrigin> _origins = [];

    /// <summary>The tools the rule covers, by name.</summary>
    public IReadOnlyList<string> Tools { get => _tools; init => _tools = Frozen.List(value); }

    /// <summary>The lowest risk class the rule covers: every tool of this class or above; none when null.</summary>
    public ToolRisk? MinimumRisk { get; init; }

    /// <summary>Who may approve, such as <c>group:support-leads</c> or <c>user:ana</c>. At least one.</summary>
    public IReadOnlyList<string> Approvers { get => _approvers; init => _approvers = Frozen.List(value); }

    /// <summary>How long a request waits for a decision; the deployment's default when null.</summary>
    public TimeSpan? Expiry { get; init; }

    /// <summary>The origins of the calls the rule covers; every origin when empty.</summary>
    public IReadOnlyList<ToolCallOrigin> Origins { get => _origins; init => _origins = Frozen.List(value); }

    /// <summary>A predicate over the call: the rule covers a call only when it holds. A predicate that throws is taken to hold, so that the call
    /// waits for approval (SEC-9). Code only; not part of the configuration hash.</summary>
    public Func<ApprovalCall, bool>? When { get; init; }

    /// <summary>How many distinct approvers must approve. Default: one.</summary>
    public int RequiredApprovers { get; init; } = 1;

    /// <summary>What happens when nobody decides in time. Default: <see cref="ApprovalExpiryAction.Reject"/>; <see cref="ApprovalExpiryAction.Approve"/>
    /// needs <c>Prism:Agents:Approvals:AllowApproveOnExpiry</c>.</summary>
    public ApprovalExpiryAction OnExpiry { get; init; }

    /// <summary>Who joins the approvers when the request first expires.</summary>
    public IReadOnlyList<string> EscalationAssignees { get => _escalation; init => _escalation = Frozen.List(value); }

    /// <summary>Whether an approver may edit the arguments.</summary>
    public bool AllowEdit { get; init; }

    /// <summary>Whether the user the run acts for is refused as an approver.</summary>
    public bool SeparateFromRequester { get; init; }

    /// <summary>Whether a tenant may only tighten the rule, never relax it (HIL-10). The deployment's rules are always locked.</summary>
    public bool Locked { get; init; }

    /// <summary>Why the rule asks, for the approver; a sentence naming the tool and the approvers when null.</summary>
    public string? Reason { get; init; }

    /// <summary>Whether the rule covers a tool, by name or by risk class.</summary>
    /// <param name="tool">The tool's descriptor.</param>
    /// <returns>Whether a call of the tool needs approval under this rule, before its origin and predicate are considered.</returns>
    public bool Covers(ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return Tools.Contains(tool.Name, StringComparer.Ordinal) || (MinimumRisk is { } risk && tool.Risk >= risk);
    }

    /// <summary>The approver rules of a request that this rule raises.</summary>
    /// <param name="defaultExpiry">The deployment's default expiry, for a rule that sets none.</param>
    /// <returns>The approver rules.</returns>
    public ApproverRules ToApproverRules(TimeSpan defaultExpiry) => new()
    {
        Assignees = Approvers,
        RequiredApprovers = RequiredApprovers,
        ExpiresAfter = Expiry ?? defaultExpiry,
        OnExpiry = OnExpiry,
        EscalationAssignees = EscalationAssignees,
        AllowEdit = AllowEdit,
        SeparateFromRequester = SeparateFromRequester,
    };

    /// <inheritdoc />
    public bool Equals(ApprovalRule? other) =>
        other is not null && Tools.SequenceEqual(other.Tools, StringComparer.Ordinal) && MinimumRisk == other.MinimumRisk
        && Approvers.SequenceEqual(other.Approvers, StringComparer.Ordinal) && Expiry == other.Expiry && Origins.SequenceEqual(other.Origins)
        && ReferenceEquals(When, other.When) && RequiredApprovers == other.RequiredApprovers && OnExpiry == other.OnExpiry
        && EscalationAssignees.SequenceEqual(other.EscalationAssignees, StringComparer.Ordinal) && AllowEdit == other.AllowEdit
        && SeparateFromRequester == other.SeparateFromRequester && Locked == other.Locked && string.Equals(Reason, other.Reason, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Tools.Count, MinimumRisk, Approvers.Count, Expiry, RequiredApprovers, OnExpiry, Locked);
}
