using System.Security.Claims;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>The administration of tenants (design 09, sections 2 and 5; TEN-5, TEN-8, TEN-13): creating a tenant, and reading and changing its
/// settings. Every member takes the caller, who is recorded with the change and audited. A change of the settings applies to runs that start
/// after it, without a restart; a run in flight keeps the version it started under.</summary>
/// <remarks>The life-cycle members (suspend, resume, delete, export) are WP-3.10's. The permission check of each member is WP-3.6's
/// (<c>tenants.manage</c>, <c>settings.read</c>, <c>settings.write</c>).</remarks>
public interface ITenantAdministration
{
    /// <summary>Creates a tenant, active, with the deployment's default settings and quotas, or returns it when it exists. A creation is
    /// audited as <c>tenant.create</c>.</summary>
    /// <param name="caller">Who creates it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="values">Its values.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The tenant.</returns>
    ValueTask<TenantRecord> CreateAsync(ClaimsPrincipal caller, TenantId tenant, NewTenant values, CancellationToken ct);

    /// <summary>Reads a version of a tenant's settings, as they were written.</summary>
    /// <param name="caller">Who reads them.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="version">The version; the current one when null.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The settings, or null when the tenant has no such version.</returns>
    ValueTask<TenantSettingsVersion?> ReadSettingsAsync(ClaimsPrincipal caller, TenantId tenant, int? version, CancellationToken ct);

    /// <summary>Writes a new version of a tenant's settings over the version the caller read. A setting that would widen the deployment's is
    /// refused with <c>settings.exceeds_deployment</c>, naming every such field; a stale write with <c>settings.version_conflict</c>. A change is
    /// audited as <c>settings.change</c> with the names of the fields that changed, never their values.</summary>
    /// <param name="caller">Who changes them; recorded as the version's author.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="expectedVersion">The version the caller read; 0 for a tenant with no settings.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The new version.</returns>
    ValueTask<TenantSettingsVersion> UpdateSettingsAsync(ClaimsPrincipal caller, TenantId tenant, TenantSettings settings, int expectedVersion, CancellationToken ct);
}
