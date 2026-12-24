using System.Text.Json;
using NpgsqlTypes;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The context items on PostgreSQL (design 02, section 4.5): <c>run_context_items</c>, under its tenant's row-level security, keyed by
/// run, step and provider key, the first write of a key kept, and going with the run by its key. Content is redacted and sealed for its row
/// like every other content column (design 02, section 9); the sources are references, kept as <c>jsonb</c>.</summary>
internal sealed class PostgreSqlContextItemStore(PostgreSqlDatabase db) : IContextItemStore
{
    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask RecordAsync(TenantId tenant, RunId run, IReadOnlyList<NewContextItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var t = Wire.Tenant(tenant);
        foreach (var item in items)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(item.ProviderKey);
        }

        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var sealedItems = items.Select(i => Sealed.Of(key, Bind.ContextItem(tenant, run.Value, i.Step, i.ProviderKey), i.Content, db.Content.Redact(tenant, i.Content))).ToArray();
        var exists = await db.RunAsync(tenant, "context.record", async session =>
        {
            await using var batch = session.Batch(
                ("SELECT EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.id = $2)", [t, run.Value]),
                ("""
                 INSERT INTO prism_agents.run_context_items (tenant_id, run_id, step_index, provider_key, cadence, content, content_sha256, sources, tokens, created_at)
                 SELECT $1, $2, u.step, u.provider_key, u.cadence, u.content, u.sha, u.sources::jsonb, u.tokens, u.at
                 FROM unnest($3::integer[], $4::text[], $5::text[], $6::bytea[], $7::bytea[], $8::text[], $9::integer[], $10::timestamptz[])
                     AS u(step, provider_key, cadence, content, sha, sources, tokens, at)
                 WHERE EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.id = $2)
                 ON CONFLICT (tenant_id, run_id, step_index, provider_key) DO NOTHING
                 """,
                [
                    t, run.Value,
                    Array(NpgsqlDbType.Integer, items.Select(i => i.Step).ToArray()),
                    Array(NpgsqlDbType.Text, items.Select(i => i.ProviderKey).ToArray()),
                    Array(NpgsqlDbType.Text, items.Select(i => Wire.Name(i.Cadence)).ToArray()),
                    Array(NpgsqlDbType.Bytea, sealedItems.Select(s => s.Envelope).ToArray()),
                    Array(NpgsqlDbType.Bytea, sealedItems.Select(s => s.Sha256).ToArray()),
                    Array(NpgsqlDbType.Text, items.Select(i => i.Sources?.GetRawText()).ToArray()),
                    Array(NpgsqlDbType.Integer, items.Select(i => i.Tokens).ToArray()),
                    Array(NpgsqlDbType.TimestampTz, items.Select(i => Wire.Utc(i.CreatedAt)).ToArray()),
                ]));
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return reader.GetBoolean(0);
        }, ct);
        if (!exists)
        {
            throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");
        }
    }

    public async ValueTask<IReadOnlyList<ContextItemRecord>> ReadAsync(TenantId tenant, RunId run, CancellationToken ct) =>
        await db.RunAsync(tenant, "context.read", async session =>
        {
            await using var batch = session.Command(
                """
                SELECT tenant_id, run_id, step_index, provider_key, cadence, content, content_sha256, sources::text, tokens, created_at
                FROM prism_agents.run_context_items WHERE tenant_id = $1 AND run_id = $2 ORDER BY step_index, provider_key
                """, Wire.Tenant(tenant), run.Value);
            var items = new List<ContextItemRecord>();
            await using var reader = await session.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                var step = reader.GetInt32(2);
                var key = reader.GetString(3);
                items.Add(new ContextItemRecord
                {
                    Tenant = new TenantId(reader.GetString(0)),
                    Run = new RunId(reader.GetString(1)),
                    Step = step,
                    ProviderKey = key,
                    Cadence = Wire.Parse<ContextCadence>(reader.GetString(4)),
                    Content = await db.Content.OpenJsonAsync(Bind.ContextItem(tenant, run.Value, step, key), reader.GetFieldValue<byte[]>(5), ct),
                    ContentSha256 = Wire.Hex(reader.GetFieldValue<byte[]>(6)),
                    Sources = reader.IsDBNull(7) ? null : JsonElement.Parse(reader.GetString(7)),
                    Tokens = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    CreatedAt = Wire.At(reader.GetDateTime(9)),
                });
            }

            return (IReadOnlyList<ContextItemRecord>)items;
        }, ct);
}
