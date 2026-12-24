using System.Globalization;
using System.Text;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Re-encrypts a tenant's content under its current key (design 02, section 9; NFR-SEC-4), so that an operator can retire an old key;
/// <c>prism-agents content rekey</c> drives it (WP-3.11). Nothing stops while it runs: it works in batches, table by table in keyset order, and a
/// value is rewritten only where it still holds what was read, so that a write of the runtime in between is never undone. A value in clear, written
/// before a key provider was registered, is encrypted too. It is resumable from the cursor of any batch, and safe to run again from the start:
/// a value already under the current key is left alone.</summary>
public sealed class ContentRekeyService
{
    private static readonly Target[] Targets =
    [
        new("sessions", ["id"], ["text"], [], [("state", "state")], (t, v) => Bind.State(t, (string)v[0]!)),
        new("session_messages", ["session_id", "seq"], ["text", "bigint"], ["run_id", "step_index", "ordinal"], [("content", "content")],
            (t, v) => Bind.Message(t, (string)v[0]!, v[2] as string, v[3] as int?, (int)v[4]!, (long)v[1]!)),
        new("runs", ["id"], ["text"], [], [("output", "output")], (t, v) => Bind.Output(t, (string)v[0]!)),
        new("run_steps", ["run_id", "step_index"], ["text", "integer"], [], [("response", "response"), ("response_redacted", "response")],
            (t, v) => Bind.Response(t, (string)v[0]!, (int)v[1]!)),
        new("run_tool_calls", ["run_id", "step_index", "call_id"], ["text", "integer", "text"], [],
            [("arguments", "arguments"), ("arguments_redacted", "arguments"), ("effective_arguments", "effective_arguments"),
                ("effective_arguments_redacted", "effective_arguments"), ("result", "result")],
            (t, v) => Bind.Arguments(t, (string)v[0]!, (int)v[1]!, (string)v[2]!)),
        new("file_chunks", ["file_id", "ordinal"], ["text", "integer"], [], [("data", "data")], (t, v) => Bind.Chunk(t, (string)v[0]!, (int)v[1]!)),

        // WP-5.3, last so that a cursor of an earlier release still names its table.
        new("run_context_items", ["run_id", "step_index", "provider_key"], ["text", "integer", "text"], [], [("content", "content")],
            (t, v) => Bind.ContextItem(t, (string)v[0]!, (int)v[1]!, (string)v[2]!)),
    ];

    private readonly PostgreSqlDatabase _db;

    internal ContentRekeyService(PostgreSqlDatabase db) => _db = db;

    /// <summary>Rewrites one batch of a tenant's content: up to <paramref name="batchSize"/> rows of one table, from a cursor.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cursor">The cursor of the previous batch; the start when null.</param>
    /// <param name="batchSize">The most rows a batch reads, from 1 to 1,000.</param>
    /// <param name="ct">Cancels the batch; what an earlier batch rewrote stays rewritten.</param>
    /// <returns>What the batch examined and rewrote, and the cursor of the next; null when the tenant's content is all under the current key.</returns>
    /// <exception cref="InvalidOperationException">No key provider is registered.</exception>
    public async ValueTask<ContentRekeyBatch> RekeyBatchAsync(TenantId tenant, string? cursor, int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 1000);
        var t = Wire.Tenant(tenant);
        var key = await _db.Content.GetSealingKeyAsync(tenant, ct)
            ?? throw new InvalidOperationException("Rekeying needs a key provider: register an IKeyProvider (design 02, section 9).");
        var (index, after) = Decode(cursor);
        var target = Targets[index];
        var rows = await _db.RunAsync(tenant, "content.rekey_read", async s =>
        {
            var parameters = new List<object?> { t };
            var where = "tenant_id = $1";
            if (after is not null)
            {
                parameters.AddRange(after);
                where += $" AND ({string.Join(", ", target.Keys)}) > ({string.Join(", ", target.Keys.Select((_, i) => $"${i + 2}::{target.KeyTypes[i]}"))})";
            }

            parameters.Add(batchSize);
            var columns = string.Join(", ", target.Keys.Concat(target.Extra).Concat(target.Contents.Select(c => c.Column)));
            await using var batch = s.Command(
                $"SELECT {columns} FROM prism_agents.{target.Table} WHERE {where} ORDER BY {string.Join(", ", target.Keys)} LIMIT ${parameters.Count}", [.. parameters]);
            var list = new List<object?[]>();
            await using var reader = await s.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                var values = new object?[reader.FieldCount];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                list.Add(values);
            }

            return list;
        }, ct);

        var updates = new List<(string, object?[])>();
        var offset = target.Keys.Length + target.Extra.Length;
        foreach (var row in rows)
        {
            for (var c = 0; c < target.Contents.Length; c++)
            {
                if (row[offset + c] is not byte[] old || string.Equals(ContentEnvelope.KeyId(old), key.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                var binding = target.Binding(tenant, row) with { Column = target.Contents[c].Bound };
                var rewritten = ContentProtector.Seal(key, binding, (await _db.Content.OpenAsync(binding, old, ct)).Span);
                var column = target.Contents[c].Column;
                var keyMatch = string.Join(" AND ", target.Keys.Select((k, i) => $"{k} = ${i + 2}"));
                updates.Add(($"UPDATE prism_agents.{target.Table} SET {column} = ${target.Keys.Length + 2} WHERE tenant_id = $1 AND {keyMatch} AND {column} = ${target.Keys.Length + 3}",
                    [t, .. row.Take(target.Keys.Length), rewritten, old]));
            }
        }

        var written = 0;
        if (updates.Count > 0)
        {
            written = await _db.RunAsync(tenant, "content.rekey_write", async s =>
            {
                await using var batch = s.Batch([.. updates]);
                return await s.ExecuteAsync(batch, ct);
            }, ct);
        }

        string? next = rows.Count == batchSize ? Encode(index, rows[^1].Take(target.Keys.Length))
            : index + 1 < Targets.Length ? Encode(index + 1, null)
            : null;
        return new ContentRekeyBatch(rows.Count, written, next);
    }

    /// <summary>Rewrites a tenant's content batch by batch until all of it is under the current key.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cursor">Where to resume; the start when null.</param>
    /// <param name="batchSize">The most rows a batch reads.</param>
    /// <param name="ct">Cancels between batches or within one.</param>
    /// <returns>How many values were rewritten.</returns>
    public async ValueTask<long> RekeyAsync(TenantId tenant, string? cursor = null, int batchSize = 200, CancellationToken ct = default)
    {
        long total = 0;
        do
        {
            var batch = await RekeyBatchAsync(tenant, cursor, batchSize, ct);
            total += batch.Rewritten;
            cursor = batch.NextCursor;
        }
        while (cursor is not null);
        return total;
    }

    // A cursor: the table's place in the order, and the key of the last row read, each part as invariant text.
    private static string Encode(int index, IEnumerable<object?>? key) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\u001F',
            new[] { index.ToString(CultureInfo.InvariantCulture) }.Concat(key?.Select(k => Convert.ToString(k, CultureInfo.InvariantCulture) ?? string.Empty) ?? []))));

    private static (int Index, object?[]? After) Decode(string? cursor)
    {
        if (cursor is null)
        {
            return (0, null);
        }

        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('\u001F');
            var index = int.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture);
            if (index < 0 || index >= Targets.Length || (parts.Length != 1 && parts.Length != Targets[index].Keys.Length + 1))
            {
                throw new FormatException("The cursor names no table, or a key of another shape.");
            }

            return (index, parts.Length == 1 ? null : parts[1..]);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException)
        {
            throw new ArgumentException("The cursor is not one a rekey returned.", nameof(cursor), exception);
        }
    }

    private sealed record Target(string Table, string[] Keys, string[] KeyTypes, string[] Extra, (string Column, string Bound)[] Contents,
        Func<TenantId, object?[], ContentBinding> Binding);
}

/// <summary>One batch of a rekey.</summary>
/// <param name="Examined">The rows read.</param>
/// <param name="Rewritten">The values rewritten under the current key.</param>
/// <param name="NextCursor">Where the next batch starts; null when the rekey is complete.</param>
public sealed record ContentRekeyBatch(int Examined, int Rewritten, string? NextCursor);
