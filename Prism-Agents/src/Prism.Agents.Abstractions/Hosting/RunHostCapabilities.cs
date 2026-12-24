namespace Prism.Agents.Hosting;

/// <summary>What a run host does beyond the port's minimum (design 08, section 1). <c>TCK-RUNHOST</c> selects its cases by them.</summary>
[Flags]
public enum RunHostCapabilities
{
    /// <summary>Nothing beyond the port.</summary>
    None = 0,

    /// <summary>Approvals are stored, listed and decided through the host's own interface.</summary>
    ApprovalQueue = 1,

    /// <summary>Assignees, quorum and expiry are enforced by the host.</summary>
    ApproverRules = 2,

    /// <summary>A tenant can tighten approval policy in the host, without a redeploy.</summary>
    TenantApprovalPolicy = 4,

    /// <summary>An operator can suspend a run and resume it.</summary>
    OperatorSuspend = 8,

    /// <summary>What the host holds of a run or a tenant can be erased.</summary>
    Erase = 16,
}
