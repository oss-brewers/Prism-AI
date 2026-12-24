namespace Prism.Agents.Approvals;

/// <summary>What a tenant's approval policy asks of a subject (design 08, section 4.5; HIL-10).</summary>
public enum ApprovalOverrideMode
{
    /// <summary>Calls need approval, whatever the author's rule says.</summary>
    RequireApproval,

    /// <summary>Calls need none, where no locked rule says they do.</summary>
    Autonomous,
}
