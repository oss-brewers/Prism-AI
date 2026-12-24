namespace Prism.Agents.Storage;

/// <summary>The status of a tenant (design 02, section 4.1).</summary>
public enum TenantStatus
{
    /// <summary>The tenant's runs are admitted.</summary>
    Active,

    /// <summary>No run of the tenant is admitted or resumed (TEN-8).</summary>
    Suspended,

    /// <summary>The tenant's deletion was requested: no run is admitted or resumed, and its data is deleted once the grace period has passed
    /// (<c>Prism:Agents:Tenancy:DeletionGrace</c>), unless the deletion is withdrawn before then (TEN-8).</summary>
    Deleting,

    /// <summary>The tenant's data is deleted. The record stays, without settings, as the mark that the deletion completed; its audit chain
    /// stays for its own retention (design 02, section 10).</summary>
    Deleted,
}
