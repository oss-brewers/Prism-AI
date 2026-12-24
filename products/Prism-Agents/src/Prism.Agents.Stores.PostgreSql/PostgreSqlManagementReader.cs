using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The one reader across tenants (design 02, section 3; TEN-14): it takes a <see cref="ManagementScope"/>, which only the authorisation
/// service makes after it has checked the permission and written the audit record, and reads in sessions of the scope <c>management</c>, which the
/// select policies admit for the role <c>prism_agents_management</c> alone and no write policy does, through the management role's data sources
/// (<see cref="ITenantConnectionResolver.ListManagementDatabasesAsync"/>; WP-9.4, R-25). It never uses a tenant's session. With databases per tenant it reads every database and merges
/// the pages by the same keyset. Internal, so that no other type of the package accepts a scope (WP-0.4's rule).</summary>
internal sealed class PostgreSqlManagementReader(PostgreSqlDatabase db) : IManagementReader
{
    public async ValueTask<Page<RunRecord>> ListRunsAsync(ManagementScope scope, ManagementRunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        var limit = Cursor.Limit(query.Limit);
        var parameters = new List<object?>();
        var where = "true";
        void Add(string condition, object value)
        {
            parameters.Add(value);
            where += " AND " + condition.Replace("@", "$" + parameters.Count, StringComparison.Ordinal);
        }

        if (query.Tenant is { } tenant)
        {
            Add("tenant_id = @", tenant.Value);
        }

        if (query.Status is { } status)
        {
            Add("status = @", Wire.Name(status));
        }

        if (query.Agent is { } agent)
        {
            Add("agent_name = @", agent);
        }

        if (query.InFlight)
        {
            where += " AND status NOT IN ('completed', 'failed', 'cancelled')";
        }

        if (query.HostReferencePrefix is { } prefix)
        {
            Add("starts_with(host_ref, @)", prefix);
        }

        AddCursor(query.Cursor, parameters, ref where);
        parameters.Add(limit + 1);
        var sql = $"SELECT {RunColumns} FROM prism_agents.runs WHERE {where} ORDER BY created_at DESC, tenant_id DESC, id DESC LIMIT ${parameters.Count}";
        var items = new List<RunRecord>();
        foreach (var database in await db.ManagementDatabasesAsync(ct))
        {
            items.AddRange(await db.RunManagementAsync(database, "management.list_runs", async s =>
            {
                await using var batch = s.Command(sql, [.. parameters]);
                var list = new List<RunRecord>();
                await using var reader = await s.ReadAsync(batch, ct);
                while (await reader.ReadAsync(ct))
                {
                    list.Add(await RunAsync(reader, db.Content, ct));
                }

                return list;
            }, ct));
        }

        return Merge(items, limit, r => (r.CreatedAt, r.Tenant.Value, r.Id.Value));
    }

    public async ValueTask<Page<TenantRecord>> ListTenantsAsync(ManagementScope scope, TenantQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        var limit = Cursor.Limit(query.Limit);
        var parameters = new List<object?>();
        var where = "true";
        if (query.Status is { } status)
        {
            parameters.Add(Wire.Name(status));
            where += $" AND status = ${parameters.Count}";
        }

        if (query.Cursor is { } cursor)
        {
            var (created, id, _) = Cursor.Decode(cursor);
            parameters.Add(created.UtcDateTime);
            parameters.Add(id);
            where += $" AND (created_at, tenant_id) < (${parameters.Count - 1}, ${parameters.Count})";
        }

        parameters.Add(limit + 1);
        var sql = $"SELECT {TenantColumns} FROM prism_agents.tenants WHERE {where} ORDER BY created_at DESC, tenant_id DESC LIMIT ${parameters.Count}";
        var items = new List<TenantRecord>();
        foreach (var database in await db.ManagementDatabasesAsync(ct))
        {
            items.AddRange(await db.RunManagementAsync(database, "management.list_tenants", async s =>
            {
                await using var batch = s.Command(sql, [.. parameters]);
                var list = new List<TenantRecord>();
                await using var reader = await s.ReadAsync(batch, ct);
                while (await reader.ReadAsync(ct))
                {
                    list.Add(Tenant(reader));
                }

                return list;
            }, ct));
        }

        var ordered = items.DistinctBy(t => t.Id).OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id.Value, StringComparer.Ordinal).Take(limit + 1).ToList();
        if (ordered.Count <= limit)
        {
            return new Page<TenantRecord>(ordered, null);
        }

        ordered.RemoveAt(limit);
        return new Page<TenantRecord>(ordered, Cursor.Encode(ordered[^1].CreatedAt, ordered[^1].Id.Value));
    }

    private static void AddCursor(string? cursor, List<object?> parameters, ref string where)
    {
        if (cursor is null)
        {
            return;
        }

        var (created, id, tenant) = Cursor.Decode(cursor, withTenant: true);
        parameters.Add(created.UtcDateTime);
        parameters.Add(tenant);
        parameters.Add(id);
        where += $" AND (created_at, tenant_id, id) < (${parameters.Count - 2}, ${parameters.Count - 1}, ${parameters.Count})";
    }

    private static Page<RunRecord> Merge(List<RunRecord> items, int limit, Func<RunRecord, (DateTimeOffset, string, string)> key)
    {
        var ordered = items.OrderByDescending(r => key(r).Item1).ThenByDescending(r => key(r).Item2, StringComparer.Ordinal)
            .ThenByDescending(r => key(r).Item3, StringComparer.Ordinal).Take(limit + 1).ToList();
        if (ordered.Count <= limit)
        {
            return new Page<RunRecord>(ordered, null);
        }

        ordered.RemoveAt(limit);
        var last = ordered[^1];
        return new Page<RunRecord>(ordered, Cursor.Encode(last.CreatedAt, last.Id.Value, last.Tenant.Value));
    }
}
