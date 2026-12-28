using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Domain;

/// <summary>
/// A tenant the deployment keeps something of (L02, section 8; C3.5): a display name, a state, and the domains whose
/// <c>domain:</c> principals open a document. A tenant is whatever a valid credential names; it has a row only when an
/// operator names it, suspends it or erases it. The tenant is a workspace's id until it becomes a string (C6.1).
/// </summary>
internal sealed class Tenant
{
    public const int MaximumDisplayNameLength = 200;

    public Tenant(TenantId tenantId, DateTimeOffset now)
    {
        TenantId = tenantId;
        State = TenantStates.Active;
        OwnDomains = [];
        CreatedAt = UpdatedAt = now;
    }

    private Tenant()
    {
        State = TenantStates.Active;
        OwnDomains = [];
    }

    public TenantId TenantId { get; private set; }

    public string? DisplayName { get; private set; }

    /// <summary><see cref="TenantStates.Active"/>, <see cref="TenantStates.Suspended"/> or <see cref="TenantStates.Erasing"/>.</summary>
    public string State { get; private set; }

    public string[] OwnDomains { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Rename(string? displayName, DateTimeOffset now)
    {
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        UpdatedAt = now;
    }

    /// <summary>The most own domains a tenant keeps.</summary>
    public const int MaximumOwnDomains = 50;

    public void SetOwnDomains(IEnumerable<string> domains, DateTimeOffset now)
    {
        OwnDomains = [.. domains.Select(domain => domain.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        UpdatedAt = now;
    }

    public void Change(string state, DateTimeOffset now)
    {
        State = state;
        UpdatedAt = now;
    }
}
