using Prism.Agents.Tools;

namespace Prism.Agents.Approvals;

/// <summary>What a tenant's policy says of one subject (design 08, section 4.5; HIL-10): require approval, or leave the calls autonomous, with
/// the approvers, the quorum and the expiry it sets. The evaluator applies it under the floor of a locked rule. Read through
/// <see cref="IApprovalPolicyOverrides"/> (WP-4.9).</summary>
/// <param name="Subject">The subject: <c>tool:&lt;name&gt;</c> or <c>risk:&lt;class&gt;</c>.</param>
/// <param name="Mode">What the tenant asks.</param>
internal sealed record ApprovalOverride(string Subject, ApprovalOverrideMode Mode)
{
    /// <summary>Who may approve, replacing the rule's where the rule is not locked; the rule's when empty.</summary>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>A quorum; the higher of this and the rule's applies.</summary>
    public int? RequiredApprovers { get; init; }

    /// <summary>An expiry; the shorter of this and the rule's applies, and it replaces the rule's where the rule is not locked.</summary>
    public TimeSpan? ExpiresAfter { get; init; }

    /// <summary>Whether the override speaks of a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>Whether it applies to the tool by name.</returns>
    public bool NamesTool(ToolDescriptor tool) => string.Equals(Subject, "tool:" + tool.Name, StringComparison.Ordinal);

    /// <summary>Whether the override speaks of a tool's risk class.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>Whether it applies to the tool by its class.</returns>
    public bool NamesRisk(ToolDescriptor tool) =>
        string.Equals(Subject, "risk:" + tool.Risk.ToString(), StringComparison.OrdinalIgnoreCase) || string.Equals(Subject, "risk:" + RiskName(tool.Risk), StringComparison.Ordinal);

    /// <summary>The override of a tenant's rule (WP-4.9).</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The override.</returns>
    public static ApprovalOverride From(TenantApprovalRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new ApprovalOverride(rule.Subject, rule.Mode) { Assignees = rule.Assignees, RequiredApprovers = rule.RequiredApprovers, ExpiresAfter = rule.ExpiresAfter };
    }

    /// <summary>The name of a risk class in a policy subject, as Prism AI Workflow's gate declarations name it: <c>read_only</c>,
    /// <c>state_changing</c>, <c>destructive</c>.</summary>
    /// <param name="risk">The class.</param>
    /// <returns>The name.</returns>
    public static string RiskName(ToolRisk risk) => risk switch
    {
        ToolRisk.ReadOnly => "read_only",
        ToolRisk.StateChanging => "state_changing",
        ToolRisk.Destructive => "destructive",
        _ => ((int)risk).ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
