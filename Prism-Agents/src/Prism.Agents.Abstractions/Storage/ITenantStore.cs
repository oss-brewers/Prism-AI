using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>Tenants, their versioned settings and their quota on concurrent runs (design 02, section 3; TEN-5, TEN-6).</summary>
public interface ITenantStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Reads a tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The tenant, or null.</returns>
    ValueTask<TenantRecord?> GetAsync(TenantId tenant, CancellationToken ct);

    /// <summary>Creates a tenant, active, or returns it when it exists.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="values">Its values.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The tenant.</returns>
    ValueTask<TenantRecord> CreateAsync(TenantId tenant, NewTenant values, CancellationToken ct);

    /// <summary>Writes a new version of a tenant's settings, conditionally on the version the writer read. A stale write is refused with
    /// <c>settings.version_conflict</c>.</summary>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="expectedVersion">The version the writer read; 0 for a tenant with no settings.</param>
    /// <param name="changedBy">Who changes them.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The new version.</returns>
    ValueTask<TenantSettingsVersion> WriteSettingsAsync(TenantId tenant, TenantSettings settings, int expectedVersion, string changedBy, CancellationToken ct);

    /// <summary>Reads a version of a tenant's settings.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="version">The version; the current one when null.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The settings, or null when there is no such version.</returns>
    ValueTask<TenantSettingsVersion?> ReadSettingsAsync(TenantId tenant, int? version, CancellationToken ct);

    /// <summary>Sets a tenant's status.</summary>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="status">The status.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the status is set.</returns>
    ValueTask SetStatusAsync(TenantId tenant, TenantStatus status, CancellationToken ct);

    /// <summary>Sets a tenant's limit for a quota.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="limit">The limit.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the limit is set.</returns>
    ValueTask WriteQuotaAsync(TenantId tenant, QuotaLimit limit, CancellationToken ct);

    /// <summary>Reads a tenant's limits for its quotas.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The limits the tenant has; the deployment's defaults apply to the others.</returns>
    ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(TenantId tenant, CancellationToken ct);
}
