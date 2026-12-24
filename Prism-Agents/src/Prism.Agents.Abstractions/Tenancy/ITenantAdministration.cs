using System.Security.Claims;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>The administration of tenants (design 09, sections 2 and 5; TEN-5, TEN-8, TEN-9, TEN-13, MEM-6): creating a tenant, reading and
/// changing its settings and quotas, suspending and resuming it, deleting it and its data, and exporting it. Every member takes the caller and
/// checks its permission first, through the host's <see cref="Security.IPermissionAuthorizer"/> (design 09, section 6); a refusal throws
/// <see cref="PermissionDeniedException"/> and is audited as <c>authorization.refused</c>. Every change is audited with the caller. A change of
/// the settings applies to runs that start after it, without a restart; a run in flight keeps the version it started under.</summary>
/// <remarks>The permissions: <c>tenants.manage</c> to create, suspend, resume and delete a tenant and to read its operations;
/// <c>settings.read</c> and <c>settings.write</c> for its settings and quotas; <c>tenants.export</c> to export it; <c>data.delete</c> to delete a
/// run, a session, a user's data or a user's memory; <c>runs.read_all_tenants</c>, asked in the system scope, to list tenants.</remarks>
public interface ITenantAdministration
{
    /// <summary>Creates a tenant, active, with the deployment's default settings and quotas, or returns it when it exists. A creation is
    /// audited as <c>tenant.create</c>. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who creates it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="values">Its values.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The tenant.</returns>
    ValueTask<TenantRecord> CreateAsync(ClaimsPrincipal caller, TenantId tenant, NewTenant values, CancellationToken ct);

    /// <summary>Reads a version of a tenant's settings, as they were written. Needs <c>settings.read</c>.</summary>
    /// <param name="caller">Who reads them.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="version">The version; the current one when null.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The settings, or null when the tenant has no such version.</returns>
    ValueTask<TenantSettingsVersion?> ReadSettingsAsync(ClaimsPrincipal caller, TenantId tenant, int? version, CancellationToken ct);

    /// <summary>Writes a new version of a tenant's settings over the version the caller read. A setting that would widen the deployment's is
    /// refused with <c>settings.exceeds_deployment</c>, naming every such field; a stale write with <c>settings.version_conflict</c>. A change is
    /// audited as <c>settings.change</c> with the names of the fields that changed, never their values. Needs <c>settings.write</c>.</summary>
    /// <param name="caller">Who changes them; recorded as the version's author.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="expectedVersion">The version the caller read; 0 for a tenant with no settings.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The new version.</returns>
    ValueTask<TenantSettingsVersion> UpdateSettingsAsync(ClaimsPrincipal caller, TenantId tenant, TenantSettings settings, int expectedVersion, CancellationToken ct);

    /// <summary>Replaces a tenant's approval policy (design 08, section 4.5; HIL-10; WP-4.9) in a new version of its settings, leaving every other
    /// setting as it is. A rule that requires approval where nothing else names an approver must name one, or the write is refused with
    /// <c>approval.rule_invalid</c>. The change applies to requests raised after it, never to one already pending. Audited as
    /// <c>policy.change</c> with the subjects that changed. Needs <c>policy.write</c>.</summary>
    /// <param name="caller">Who changes it; recorded as the version's author.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="policy">The policy.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The new version of the tenant's settings.</returns>
    ValueTask<TenantSettingsVersion> UpdateApprovalPolicyAsync(ClaimsPrincipal caller, TenantId tenant, Approvals.TenantApprovalPolicy policy, CancellationToken ct);

    /// <summary>Reads a tenant's own limits for its quotas; the deployment's defaults apply to the others. Needs <c>settings.read</c>.</summary>
    /// <param name="caller">Who reads them.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The limits.</returns>
    ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);

    /// <summary>Sets a tenant's limits for its quotas. Audited as <c>quota.change</c> with the kinds that changed. Needs <c>settings.write</c>.</summary>
    /// <param name="caller">Who changes them.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="limits">The limits.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the limits are set.</returns>
    ValueTask UpdateQuotasAsync(ClaimsPrincipal caller, TenantId tenant, IReadOnlyList<QuotaLimit> limits, CancellationToken ct);

    /// <summary>Suspends a tenant (TEN-8): new runs are refused with <c>tenant.suspended</c>, and every run of the tenant that has not ended is
    /// suspended through the run host, which takes effect at the run's next step. Audited as <c>tenant.suspend</c>. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who suspends it.</param>
    /// <param name="tenant">The tenant; it must exist and be active.</param>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the tenant is suspended.</returns>
    ValueTask SuspendAsync(ClaimsPrincipal caller, TenantId tenant, string reason, CancellationToken ct);

    /// <summary>Lifts a tenant's suspension and resumes its suspended runs. Audited as <c>tenant.resume</c>. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who resumes it.</param>
    /// <param name="tenant">The tenant; it must exist and be suspended.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the tenant is active.</returns>
    ValueTask ResumeAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);

    /// <summary>Requests the deletion of a tenant and all its data (TEN-8; design 02, section 10). The tenant starts no run from now; its data is
    /// deleted once <c>Prism:Agents:Tenancy:DeletionGrace</c> has passed, by an operation that survives a restart and must be complete within
    /// <c>Prism:Agents:Tenancy:DeletionDeadline</c>. Until the grace period has passed it can be withdrawn. Its audit records stay for their own
    /// retention. Audited as <c>tenant.delete</c>. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who requests it.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, the same for a deletion already requested.</returns>
    ValueTask<OperationId> RequestDeletionAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);

    /// <summary>Withdraws a deletion whose grace period has not passed, and gives the tenant back the status it had. Audited as
    /// <c>tenant.delete</c> with the outcome withdrawn. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who withdraws it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the deletion is withdrawn.</returns>
    /// <exception cref="AgentException"><c>tenant.deleting</c>: the deletion has started, or there is none to withdraw.</exception>
    ValueTask WithdrawDeletionAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);

    /// <summary>Reads an operation of the tenant: a deletion, an export or the deletion of a session or a user's data, with its progress and
    /// whether it is overdue. Needs <c>tenants.manage</c>.</summary>
    /// <param name="caller">Who reads it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, or null when the tenant has none of that identifier.</returns>
    ValueTask<OperationRecord?> GetOperationAsync(ClaimsPrincipal caller, TenantId tenant, OperationId operation, CancellationToken ct);

    /// <summary>Writes one archive of the tenant's data (TEN-9; design 02, section 10): a zip with a manifest that states the format and its
    /// version, a file of newline-delimited JSON for each kind of record, the content of each file, and the tenant's audit chain as an export that
    /// verifies by itself. Content is exported decrypted; credentials are never in it. Audited as <c>tenant.export</c>. Needs
    /// <c>tenants.export</c>.</summary>
    /// <param name="caller">Who exports it.</param>
    /// <param name="tenant">The tenant; it must exist.</param>
    /// <param name="destination">Where the archive is written.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, recorded as completed.</returns>
    ValueTask<OperationId> ExportAsync(ClaimsPrincipal caller, TenantId tenant, Stream destination, CancellationToken ct);

    /// <summary>Deletes a run with the runs it started, their journals, context items and files, and what the run host holds of them. Audited as
    /// <c>data.delete</c>. Needs <c>data.delete</c>.</summary>
    /// <param name="caller">Who deletes it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when nothing of the run is held.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>, before the permission is checked; <c>run.not_ended</c>: the run has not ended.</exception>
    ValueTask DeleteRunAsync(ClaimsPrincipal caller, TenantId tenant, RunId run, CancellationToken ct);

    /// <summary>Deletes a session (MEM-6): its messages and state, its runs and the runs they started with their journals, context items and
    /// files, what the run host holds of each, and the session's tags in Prism Gateway's usage records. Audited as <c>data.delete</c>. Needs
    /// <c>data.delete</c>.</summary>
    /// <param name="caller">Who deletes it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, recorded as completed.</returns>
    /// <exception cref="AgentException"><c>session.busy</c>: a run is advancing the session.</exception>
    ValueTask<OperationId> DeleteSessionAsync(ClaimsPrincipal caller, TenantId tenant, SessionId session, CancellationToken ct);

    /// <summary>Deletes what Prism-Agents holds of a user (MEM-6, TEN-8): the user's sessions and runs as <see cref="DeleteSessionAsync"/> deletes
    /// them, what every registered <c>IUserDataEraser</c> holds for the user, and the user's tags in Prism Gateway's usage records. Audit records
    /// stay. Audited as <c>data.delete</c>. Needs <c>data.delete</c>.</summary>
    /// <param name="caller">Who deletes it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The user.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, recorded as completed.</returns>
    ValueTask<OperationId> DeleteUserDataAsync(ClaimsPrincipal caller, TenantId tenant, UserId user, CancellationToken ct);

    /// <summary>Deletes a user's memory (MEM-6): what every registered <c>IUserDataEraser</c> holds for the user. Audited as <c>data.delete</c>.
    /// Needs <c>data.delete</c>.</summary>
    /// <param name="caller">Who deletes it.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The user.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The operation, recorded as completed.</returns>
    ValueTask<OperationId> DeleteUserMemoryAsync(ClaimsPrincipal caller, TenantId tenant, UserId user, CancellationToken ct);

    /// <summary>Lists the tenants of the deployment (TEN-14): a read across tenants, which needs <c>runs.read_all_tenants</c> asked in the system
    /// scope, and is audited as <c>runs.read_all_tenants</c> in the system chain before anything is read.</summary>
    /// <param name="caller">Who lists them.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<TenantRecord>> ListTenantsAsync(ClaimsPrincipal caller, TenantQuery query, CancellationToken ct);
}
