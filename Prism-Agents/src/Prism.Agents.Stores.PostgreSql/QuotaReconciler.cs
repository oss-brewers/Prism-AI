using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Recounts the quota on concurrent runs from the run records (design 09, section 3; TEN-6). The counter in <c>quota_usage</c> is taken by
/// <c>create_run</c> and moved by the trigger <c>runs_concurrent_count</c> in the transaction that changes a run's status, so it does not drift on
/// its own; the reconciler corrects one that something outside the stores moved (a manual change, a restore, a script that bypassed the trigger),
/// and reports what it changed. It locks the tenant's counter while it counts, so that no admission moves between the count and the write.</summary>
public sealed class QuotaReconciler
{
    private readonly PostgreSqlDatabase _db;

    internal QuotaReconciler(PostgreSqlDatabase db) => _db = db;

    /// <summary>Recounts one tenant's concurrent runs.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the recount.</param>
    /// <returns>The counter before and after.</returns>
    public async ValueTask<QuotaReconciliation> ReconcileAsync(TenantId tenant, CancellationToken ct) =>
        await _db.RunAsync(tenant, "quota.reconcile", async s =>
        {
            await using var batch = s.Command("SELECT before_used, after_used FROM prism_agents.reconcile_concurrent_runs($1, $2)",
                Wire.Tenant(tenant), Wire.Utc(_db.Time.GetUtcNow()));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return new QuotaReconciliation(tenant, reader.GetInt64(0), reader.GetInt64(1));
        }, ct);

    /// <summary>Recounts the concurrent runs of every tenant that has a counter, in every database.</summary>
    /// <param name="ct">Cancels the recount.</param>
    /// <returns>The tenants whose counter changed, with the counter before and after.</returns>
    public async ValueTask<IReadOnlyList<QuotaReconciliation>> ReconcileAllAsync(CancellationToken ct)
    {
        var changed = new List<QuotaReconciliation>();
        foreach (var database in await _db.Connections.ListDatabasesAsync(ct))
        {
            var tenants = await _db.RunManagementAsync(database, "quota.list", async s =>
            {
                await using var batch = s.Command("SELECT tenant_id FROM prism_agents.quota_usage WHERE kind = 'concurrent_runs' ORDER BY tenant_id");
                var list = new List<TenantId>();
                await using var reader = await s.ReadAsync(batch, ct);
                while (await reader.ReadAsync(ct))
                {
                    list.Add(new TenantId(reader.GetString(0)));
                }

                return list;
            }, ct);
            foreach (var tenant in tenants)
            {
                if (await ReconcileAsync(tenant, ct) is { Changed: true } reconciliation)
                {
                    changed.Add(reconciliation);
                }
            }
        }

        return changed;
    }
}

/// <summary>What a recount of a tenant's concurrent runs found.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Before">The counter before.</param>
/// <param name="After">The counter after: the tenant's root runs that are pending or running.</param>
public sealed record QuotaReconciliation(TenantId Tenant, long Before, long After)
{
    /// <summary>Whether the counter was wrong.</summary>
    public bool Changed => Before != After;
}
