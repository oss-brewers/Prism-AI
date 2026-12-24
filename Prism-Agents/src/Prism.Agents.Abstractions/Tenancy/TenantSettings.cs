using Prism.Agents.Approvals;
using Prism.Agents.Sandbox;

namespace Prism.Agents.Tenancy;

/// <summary>A tenant's settings, layered over the deployment's (design 09, section 2; TEN-5). A setting may narrow the deployment's and never
/// widen it: a write that would widen one is refused with <c>settings.exceeds_deployment</c>, and a stored value that a lowered deployment
/// value made wider is clamped when it is read. Model credentials and permitted models are Prism Gateway's tenant settings (GWY-5). Settings
/// hold references to secrets, never secrets. Equal by value.</summary>
/// <remarks>MCP server registrations, guardrails, and hosted tools join with the work packages that read them
/// (WP-2.7, WP-2.8, WP-4.9, WP-3.10, WP-6.10; STATUS.md, section 4).</remarks>
public sealed record TenantSettings
{
    /// <summary>The tenant's ceiling for each limit of a run, at or below the deployment's; the deployment's alone when null.</summary>
    public RunLimits? LimitCeiling { get; init; }

    /// <summary>Which tools the tenant permits, among those the deployment permits.</summary>
    public ToolPolicy Tools { get; init; } = new();

    /// <summary>Whether content may reach the tenant's spans; on only when the deployment's <c>Prism:Agents:Telemetry:CaptureContent</c> is on too.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>The tenant's sandbox policy: a higher minimum level, lower limits, destinations among the deployment's.</summary>
    public SandboxPolicy Sandbox { get; init; } = new();

    /// <summary>The tenant's retention periods, within the deployment's bounds (WP-3.10).</summary>
    public RetentionSettings Retention { get; init; } = new();

    /// <summary>The tenant's approval policy (design 08, section 4.5; WP-4.9): which tools or risk classes need approval beyond the author's
    /// rules, under which approvers. Written through <c>ITenantAdministration.UpdateApprovalPolicyAsync</c>, which needs <c>policy.write</c>.</summary>
    public TenantApprovalPolicy Approvals { get; init; } = new();

    /// <summary>The tenant's connection to its Prism-RAG (design 07, section 6.2; CTX-4; WP-5.5): none by default, and then the tenant's agents
    /// have no knowledge tools and no retrieval. Read for each run, so that a change applies without a restart.</summary>
    public PrismRagSettings PrismRag { get; init; } = new();
}
