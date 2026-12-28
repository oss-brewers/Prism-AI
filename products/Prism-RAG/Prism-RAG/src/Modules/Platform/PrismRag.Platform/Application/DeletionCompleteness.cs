using Npgsql;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// Verifies that a deletion removed the derived data of what was deleted (NFR-PRIV-003; L09, section 9): rows of the
/// database's tables, blobs, and what each module and store keeps elsewhere, which its <see cref="IDeletionProbe"/> looks
/// for (index records, memory records, secrets). Used by the deletion tests, by the administration's report, and by a
/// tenant's erasure, which completes only when the check finds nothing. For a tenant, every table of
/// <see cref="TenantTables"/> must hold no row of it and its blob prefix must be empty; for a document or a dataset, no
/// column of such a table in the tenant may hold its id, but those of the records that are kept by design. The tables
/// without the policy (the outbox, the inbox and the job queue) keep their records for their own retention and are not
/// looked in. The check runs in a system scope, which it audits, and asks each probe in the target tenant's scope.
/// </summary>
internal sealed class DeletionCompletenessChecker(IEnumerable<IDeletionProbe> probes, SystemScope system, TimeProvider clock, PersistenceOptions? options = null, IBlobStore? blobs = null)
{
    /// <summary>
    /// The tables that keep the id of a deleted document or dataset by design, each for its own retention: usage records
    /// and operations name the resource they counted or worked on, webhook deliveries carry the event that told of the
    /// deletion, and the ingestion log and the run records of the pipelines name the document a run was for (FR-DS-014;
    /// the retention policy's logs and run history). None holds content.
    /// </summary>
    public static readonly IReadOnlySet<string> RecordTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "usage_events", "usage_daily", "operations", "webhook_deliveries", "ingestion_runs", "ingestion_messages", "runs",
    };

    private const string Columns = """
        SELECT c.table_name, c.column_name, c.data_type
        FROM information_schema.columns c
        WHERE c.table_schema = current_schema() AND c.table_name = ANY(@tables)
          AND (c.data_type IN ('uuid', 'text', 'character varying', 'jsonb', 'json', 'ARRAY') OR c.udt_name = 'citext')
        ORDER BY 1, 2
        """;

    public async Task<DeletionReportResponse> CheckAsync(DeletionTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        // The administrator checks any tenant, whichever the request acts in: the check crosses tenants.
        using var crossing = system.Begin($"deletion check of {KindName(target.Kind)} {target.Id} in tenant {target.Tenant}");
        var remnants = new List<DeletionRemnant>();
        var looked = new List<string>();
        if (options is not null)
        {
            looked.Add("database");
            remnants.AddRange(await RowsAsync(target, cancellationToken).ConfigureAwait(false));
        }

        if (blobs is not null)
        {
            looked.Add("blobs");
            remnants.AddRange(await BlobsAsync(target, cancellationToken).ConfigureAwait(false));
        }

        foreach (var probe in probes)
        {
            looked.Add(probe.Name);
            using (WorkspaceScope.Begin(target.Tenant))
            {
                remnants.AddRange(await probe.FindAsync(target, cancellationToken).ConfigureAwait(false));
            }
        }

        return new DeletionReportResponse(KindName(target.Kind), target.Id, target.Tenant, remnants.Count == 0, remnants, looked, clock.GetUtcNow());
    }

    public static string KindName(DeletionTargetKind kind) => kind switch
    {
        DeletionTargetKind.Document => "document",
        DeletionTargetKind.Dataset => "dataset",
        _ => "tenant",
    };

    private async Task<IReadOnlyList<DeletionRemnant>> BlobsAsync(DeletionTarget target, CancellationToken cancellationToken)
    {
        BlobPrefix? prefix = target.Kind switch
        {
            DeletionTargetKind.Tenant => BlobPrefix.ForWorkspace(target.Tenant),
            DeletionTargetKind.Document => BlobPrefix.ForDocument(target.Tenant, DocumentId.FromGuid(target.Value)),
            _ => null,
        };
        if (prefix is null)
        {
            return [];
        }

        long count = 0;
        await foreach (var _ in blobs!.ListAsync(prefix.Value, cancellationToken).ConfigureAwait(false))
        {
            count++;
        }

        return count > 0 ? [new DeletionRemnant("blobs", prefix.Value.ToString(), count)] : [];
    }

    private async Task<IReadOnlyList<DeletionRemnant>> RowsAsync(DeletionTarget target, CancellationToken cancellationToken)
    {
        var remnants = new List<DeletionRemnant>();
        var connection = new NpgsqlConnection(options!.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var tables = await TenantTables.ListAsync(connection, cancellationToken).ConfigureAwait(false);

            // The session acts in the tenant as the application does, so that the policy confines every read to it.
            await ExecuteAsync(connection, PostgresDialect.Instance.SessionScope(options.ApplicationRole, "tenant", "scope"), cancellationToken, ("tenant", target.Tenant.Value), ("scope", string.Empty)).ConfigureAwait(false);
            if (target.Kind == DeletionTargetKind.Tenant)
            {
                foreach (var table in tables)
                {
                    var count = await CountAsync(connection, $"SELECT count(*) FROM \"{SqlIdentifier.Require(table, nameof(table))}\" WHERE tenant_id = @value", target.Tenant.Value, cancellationToken).ConfigureAwait(false);
                    if (count > 0)
                    {
                        remnants.Add(new DeletionRemnant("database", table, count));
                    }
                }

                return remnants;
            }

            var searched = tables.Where(table => !RecordTables.Contains(table)).ToArray();
            var columns = await ReadAsync(connection, Columns, command => command.Parameters.AddWithValue("tables", searched), reader => (Table: reader.GetString(0), Column: reader.GetString(1), Type: reader.GetString(2)), cancellationToken).ConfigureAwait(false);
            var texts = new[] { target.Id, target.Value.ToString("D"), target.Value.ToString("N") }.Distinct(StringComparer.Ordinal).ToArray();
            foreach (var (table, column, type) in columns)
            {
                var quoted = $"\"{SqlIdentifier.Require(table, nameof(table))}\".\"{SqlIdentifier.Require(column, nameof(column))}\"";
                long count = type == "uuid"
                    ? await CountAsync(connection, $"SELECT count(*) FROM \"{table}\" WHERE {quoted} = @value", target.Value, cancellationToken).ConfigureAwait(false)
                    : await CountAsync(connection, $"SELECT count(*) FROM \"{table}\" WHERE {quoted}::text LIKE ANY(@value)", texts.Select(text => "%" + text + "%").ToArray(), cancellationToken).ConfigureAwait(false);
                if (count > 0)
                {
                    remnants.Add(new DeletionRemnant("database", $"{table}.{column}", count));
                }
            }
        }

        return remnants;
    }

#pragma warning disable CA2100 // The table and column names come from the catalogue and are checked; every value goes in a parameter.
    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, object value, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("value", value);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        await using (command.ConfigureAwait(false))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<List<T>> ReadAsync<T>(NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? prepare, Func<NpgsqlDataReader, T> read, CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        var command = new NpgsqlCommand(sql, connection);
        await using (command.ConfigureAwait(false))
        {
            prepare?.Invoke(command);
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(read(reader));
                }
            }
        }

        return rows;
    }
#pragma warning restore CA2100
}
