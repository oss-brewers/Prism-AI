namespace Prism.Agents.Sandbox;

/// <summary>What a run asks a sandbox for (design 10, sections 1 to 3).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Session">The run's session.</param>
/// <param name="Language">The language of the programs.</param>
internal sealed record SandboxAcquireRequest(Tenancy.TenantId Tenant, SessionId Session, string Language)
{
    /// <summary>The agent's own policy; none when null.</summary>
    public SandboxPolicy? Agent { get; init; }

    /// <summary>The version of the tenant's settings the run started under; the current version when null.</summary>
    public int? SettingsVersion { get; init; }

    /// <summary>Whether code has run in the session before, as the session's history says: a run that resumes in another process knows it,
    /// and a new sandbox then means that what those programs kept in memory is gone (design 10, section 3).</summary>
    public bool HadExecutions { get; init; }
}

/// <summary>Which provider would serve a request, at which level, with which spec: what the runtime can state before any code runs.</summary>
/// <param name="Provider">The provider chosen.</param>
/// <param name="ProbedIsolation">The level its probe found.</param>
/// <param name="Spec">The spec it is asked for.</param>
internal sealed record SandboxPlan(ISandboxProvider Provider, SandboxIsolation ProbedIsolation, SandboxSpec Spec);

/// <summary>A sandbox acquired under the policy, with the level it was established at: what the run's events and the audit record of each
/// execution state (design 10, sections 2 and 13).</summary>
/// <param name="Sandbox">The sandbox, which the caller disposes of.</param>
/// <param name="ProviderId">The provider's id.</param>
/// <param name="Isolation">The level established for this sandbox, at or above the minimum.</param>
/// <param name="Spec">The spec it was acquired for.</param>
internal sealed record SandboxAcquisition(ISandbox Sandbox, string ProviderId, SandboxIsolation Isolation, SandboxSpec Spec)
{
    /// <summary>Whether the session had a sandbox with state and this one is new, so that what earlier programs kept in memory is gone: the
    /// sandbox was removed at its idle limit or its maximum age, or the run resumed in another process. Set by <see cref="SandboxSessionManager"/>.</summary>
    public bool StateLost { get; init; }

    /// <summary>What the model is told when <see cref="StateLost"/> is true; null otherwise.</summary>
    public string? Notice { get; init; }
}
