using Prism.Agents.Approvals;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>One of the deployment's approval rules, as configuration binds it (<c>Prism:Agents:Approvals:Rules:&lt;n&gt;</c>; design 08,
/// section 4.1): the calls it covers, by tool or by risk class, and who may approve. Always locked.</summary>
public sealed class DeploymentApprovalRule
{
    /// <summary>The tools the rule covers, by name.</summary>
    public IList<string> Tools { get; set; } = [];

    /// <summary>The lowest risk class the rule covers; none when null.</summary>
    public ToolRisk? MinimumRisk { get; set; }

    /// <summary>The origins of the calls the rule covers; every origin when empty.</summary>
    public IList<ToolCallOrigin> Origins { get; set; } = [];

    /// <summary>Who may approve, such as <c>group:security</c>. At least one.</summary>
    public IList<string> Approvers { get; set; } = [];

    /// <summary>How many distinct approvers must approve. Default: one.</summary>
    public int RequiredApprovers { get; set; } = 1;

    /// <summary>How long a request waits; <see cref="ApprovalsOptions.DefaultExpiry"/> when null.</summary>
    public TimeSpan? Expiry { get; set; }

    /// <summary>What happens when nobody decides in time. Default: reject.</summary>
    public ApprovalExpiryAction OnExpiry { get; set; }

    /// <summary>Who joins the approvers when the request first expires.</summary>
    public IList<string> EscalationAssignees { get; set; } = [];

    /// <summary>Whether an approver may edit the arguments.</summary>
    public bool AllowEdit { get; set; }

    /// <summary>Whether the user the run acts for is refused as an approver.</summary>
    public bool SeparateFromRequester { get; set; }

    /// <summary>Why the rule asks, for the approver.</summary>
    public string? Reason { get; set; }

    /// <summary>The rule as the policy evaluates it: locked.</summary>
    /// <returns>The rule.</returns>
    public ApprovalRule ToRule() => new()
    {
        Tools = [.. Tools],
        MinimumRisk = MinimumRisk,
        Origins = [.. Origins],
        Approvers = [.. Approvers],
        RequiredApprovers = RequiredApprovers,
        Expiry = Expiry,
        OnExpiry = OnExpiry,
        EscalationAssignees = [.. EscalationAssignees],
        AllowEdit = AllowEdit,
        SeparateFromRequester = SeparateFromRequester,
        Reason = Reason,
        Locked = true,
    };
}
