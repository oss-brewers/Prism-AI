namespace Prism.Agents.Storage;

/// <summary>The status of a tenant (design 02, section 4.1).</summary>
public enum TenantStatus
{
    /// <summary>The tenant's runs are admitted.</summary>
    Active,

    /// <summary>No run of the tenant is admitted or resumed (TEN-8).</summary>
    Suspended,

    /// <summary>The tenant's data is being deleted.</summary>
    Deleting,
}
