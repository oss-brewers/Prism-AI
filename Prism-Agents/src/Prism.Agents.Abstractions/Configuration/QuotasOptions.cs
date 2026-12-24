namespace Prism.Agents;

/// <summary>The deployment's defaults for the quota Prism-Agents keeps (design 09, section 3; TEN-6): <c>Prism:Agents:Quotas</c>. A tenant's own
/// limit in its quotas replaces a default, within the deployment's ceiling: a tenant's limit can never exceed it (the narrowing rule of design 09,
/// section 2; WP-9.4, R-3). Quotas on tokens and cost are Prism Gateway's.</summary>
public sealed class QuotasOptions
{
    /// <summary>The most root runs of a tenant that are pending or running at once, for a tenant without a limit of its own; none when null.
    /// Default: none.</summary>
    public int? DefaultConcurrentRuns { get; set; }

    /// <summary>The ceiling of a tenant's own limit on concurrent runs: a tenant administrator may set any limit up to it, and a write above it is
    /// refused with <c>settings.exceeds_deployment</c> and audited; a limit stored above it, before the ceiling was lowered, is applied as the
    /// ceiling. When null the ceiling is <see cref="DefaultConcurrentRuns"/>, so that a tenant can lower the deployment's default and not raise it;
    /// when both are null there is no ceiling. Default: null.</summary>
    public int? MaxConcurrentRuns { get; set; }

    /// <summary>The share of a tenant's limit on concurrent runs at which an admission writes a warning to the log and increments
    /// <c>prism.agents.quota.warnings</c>, from above 0 to 1. Default: 0.8.</summary>
    public double WarningFraction { get; set; } = 0.8;
}
