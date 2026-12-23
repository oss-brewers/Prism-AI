using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Tenants, their versioned settings and their quota on concurrent runs, on PostgreSQL (design 02, section 4.1). A settings write is
/// conditional on the version the writer read, in one function.</summary>
internal sealed class PostgreSqlTenantStore(PostgreSqlDatabase db) : ITenantStore
{
    private static readonly string WriteSettingsCall = Call("write_settings", "text", "jsonb", "integer", "text", "timestamptz");

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<TenantRecord?> GetAsync(TenantId tenant, CancellationToken ct) =>
        await db.RunAsync(tenant, "tenant.get", async s =>
        {
            await using var batch = s.Command($"SELECT {TenantColumns} FROM prism_agents.tenants WHERE tenant_id = $1", Wire.Tenant(tenant));
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? Tenant(reader) : null;
        }, ct);

    public async ValueTask<TenantRecord> CreateAsync(TenantId tenant, NewTenant values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(values);
        var t = Wire.Tenant(tenant);
        return await db.RunAsync(tenant, "tenant.create", async s =>
        {
            await using var batch = s.Batch(
                ("INSERT INTO prism_agents.tenants (tenant_id, status, display_name, created_at) VALUES ($1, 'active', $2, $3) ON CONFLICT (tenant_id) DO NOTHING",
                    [t, Rows.Typed(NpgsqlTypes.NpgsqlDbType.Text, values.DisplayName), Wire.Utc(values.CreatedAt)]),
                ($"SELECT {TenantColumns} FROM prism_agents.tenants WHERE tenant_id = $1", [t]));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return Tenant(reader);
        }, ct);
    }

    public async ValueTask<TenantSettingsVersion> WriteSettingsAsync(TenantId tenant, TenantSettings settings, int expectedVersion, string changedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(changedBy);
        var changedAt = Wire.Micro(db.Time.GetUtcNow());
        return await db.RunAsync(tenant, "tenant.write_settings", async s =>
        {
            await using var batch = s.Command(WriteSettingsCall, Wire.Tenant(tenant), StoreJson.Write(settings), expectedVersion, changedBy, changedAt.UtcDateTime);
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return new TenantSettingsVersion { Tenant = tenant, Version = reader.GetInt32(0), Settings = settings, ChangedBy = changedBy, ChangedAt = changedAt };
        }, ct);
    }

    public async ValueTask<TenantSettingsVersion?> ReadSettingsAsync(TenantId tenant, int? version, CancellationToken ct) =>
        await db.RunAsync(tenant, "tenant.read_settings", async s =>
        {
            await using var batch = s.Command("""
                SELECT st.version, st.settings::text, st.changed_by, st.changed_at FROM prism_agents.tenant_settings st
                WHERE st.tenant_id = $1 AND st.version = coalesce($2::integer, (SELECT t.settings_version FROM prism_agents.tenants t WHERE t.tenant_id = $1))
                """, Wire.Tenant(tenant), Rows.Typed(NpgsqlTypes.NpgsqlDbType.Integer, version));
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct)
                ? new TenantSettingsVersion
                {
                    Tenant = tenant,
                    Version = reader.GetInt32(0),
                    Settings = StoreJson.Read<TenantSettings>(reader.GetString(1)),
                    ChangedBy = reader.GetString(2),
                    ChangedAt = Wire.At(reader.GetDateTime(3)),
                }
                : null;
        }, ct);

    public async ValueTask SetStatusAsync(TenantId tenant, TenantStatus status, CancellationToken ct)
    {
        var at = Wire.Utc(db.Time.GetUtcNow());
        await db.RunAsync(tenant, "tenant.set_status", async s =>
        {
            await using var batch = s.Command("""
                UPDATE prism_agents.tenants t SET status = $2,
                    suspended_at = CASE WHEN $2 = 'suspended' AND t.status <> 'suspended' THEN $3 ELSE t.suspended_at END
                WHERE t.tenant_id = $1
                """, Wire.Tenant(tenant), Wire.Name(status), at);
            return await s.ExecuteAsync(batch, ct) > 0 ? 0 : throw new InvalidOperationException($"The tenant '{tenant}' does not exist.");
        }, ct);
    }

    public async ValueTask WriteQuotaAsync(TenantId tenant, QuotaLimit limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(limit.Limit);
        var at = Wire.Utc(db.Time.GetUtcNow());
        await db.RunAsync(tenant, "tenant.write_quota", async s =>
        {
            await using var batch = s.Command("""
                INSERT INTO prism_agents.tenant_quotas (tenant_id, kind, limit_value, updated_at) VALUES ($1, $2, $3, $4)
                ON CONFLICT (tenant_id, kind) DO UPDATE SET limit_value = EXCLUDED.limit_value, updated_at = EXCLUDED.updated_at
                """, Wire.Tenant(tenant), Wire.Name(limit.Kind), limit.Limit, at);
            return await s.ExecuteAsync(batch, ct);
        }, ct);
    }

    public async ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(TenantId tenant, CancellationToken ct) =>
        await db.RunAsync<IReadOnlyList<QuotaLimit>>(tenant, "tenant.read_quotas", async s =>
        {
            await using var batch = s.Command("SELECT kind, limit_value FROM prism_agents.tenant_quotas WHERE tenant_id = $1 ORDER BY kind", Wire.Tenant(tenant));
            var limits = new List<QuotaLimit>();
            await using var reader = await s.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                limits.Add(new QuotaLimit(Wire.Parse<QuotaKind>(reader.GetString(0)), reader.GetInt64(1)));
            }

            return limits;
        }, ct);
}
