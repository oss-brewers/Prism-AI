namespace Prism.Agents.Storage;

/// <summary>A quota that Prism-Agents keeps (design 05, section 1; design 09, section 3). Quotas on tokens and cost are Prism Gateway's.</summary>
public enum QuotaKind
{
    /// <summary>The tenant's root runs that are pending or running at once.</summary>
    ConcurrentRuns,
}
