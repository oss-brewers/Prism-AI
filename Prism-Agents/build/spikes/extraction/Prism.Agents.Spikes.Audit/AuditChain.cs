using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Prism.Agents.Tenancy;

// Lifted from Prism-RAG src/Modules/Platform/PrismRag.Platform/Infrastructure/PlatformInfrastructure.cs: AuditTables, AuditLogWriter and the
// walk of AuditLogReader.VerifyAsync. What changed, and why, is marked "Spike:". Left behind from the same file: AuditEventRow,
// PlatformDbContext and AuditEventConfiguration (EF Core, Prism-RAG's persistence), and AuditLogReader.ListAsync and ExportAsync (EF Core
// queries over Prism-RAG's schema, with Prism-RAG's filters and its export shape).
namespace Prism.Agents.Spikes.Audit;

/// <summary>The audit table and the statements that keep it.</summary>
public static class AuditTables // Spike: internal in Prism-RAG; public so that the parity tests, in another assembly, reach it.
{
    public const string Events = "audit_events";

    /// <summary>The key of the advisory lock that puts appends in one line, so that each record chains to the one before.</summary>
    public const long ChainLock = 0x5052_4953_4155_4449; // "PRISAUDI"

    /// <summary>The schema the writer needs: Prism-RAG's, as PrismRagAuditSchema.sql gives it.</summary>
    // Spike: added. In Prism-RAG the schema is an EF Core migration of the Platform module.
    public static string Schema
    {
        get
        {
            using var stream = typeof(AuditTables).Assembly.GetManifestResourceStream("PrismRagAuditSchema.sql")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    /// <summary>The hash a record carries: the SHA-256 of the previous hash and of the record's fields, as hex.</summary>
    public static string HashOf(string previous, long sequence, DateTimeOffset at, AuditRecord record, string details)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = string.Join(
            '\u001f',
            previous,
            sequence.ToString(CultureInfo.InvariantCulture),
            at.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.Tenant?.Value ?? string.Empty, // Spike: record.Workspace?.Value.ToString(), the Guid's 36 characters; now the tenant's id as it is.
            record.Actor?.Value ?? string.Empty, // Spike: record.Actor?.Value.ToString(), the Guid's 36 characters; now the subject as it is.
            record.Action,
            record.Outcome,
            record.TargetKind ?? string.Empty,
            record.TargetId ?? string.Empty,
            record.SourceAddress ?? string.Empty,
            details);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The details as JSON with sorted keys, so that the same details always hash alike.</summary>
    public static string DetailsOf(IReadOnlyDictionary<string, string>? details) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(details?.ToDictionary() ?? [], StringComparer.Ordinal));
}

/// <summary>
/// Appends to the audit log (FR-ID-040): in a transaction of its own, under an advisory lock, each record carries the
/// hash of the one before and its own, so that a changed or removed record breaks the chain at that point.
/// </summary>
// Spike: PersistenceOptions (Prism-RAG's options of its database) became the connection string; internal became public.
public sealed class AuditLogWriter(string connectionString, TimeProvider timeProvider) : IAuditLog
{
    public async Task AppendAsync(AuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var connection = new NpgsqlConnection(connectionString); // Spike: options.ConnectionString.
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Spike: PostgresDialect.Instance.AdvisoryTransactionLock("key") (Prism-RAG's dialect of its relational stores) is the text it returns.
                await ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock(@key)", cancellationToken, ("key", AuditTables.ChainLock)).ConfigureAwait(false);
                var previous = (string?)await ScalarAsync(connection, transaction, $"SELECT hash FROM {AuditTables.Events} ORDER BY sequence DESC LIMIT 1", cancellationToken).ConfigureAwait(false) ?? string.Empty;
                var sequence = Convert.ToInt64(await ScalarAsync(connection, transaction, "SELECT nextval('audit_events_sequence')", cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                // To the microsecond, as PostgreSQL keeps it, so that the hash of what is read back is the hash of what was written.
                var now = timeProvider.GetUtcNow();
                var at = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % 10), TimeSpan.Zero);
                var details = AuditTables.DetailsOf(record.Details);
                await ExecuteAsync(
                    connection,
                    transaction,
                    $"""
                    INSERT INTO {AuditTables.Events} (sequence, at, workspace_id, actor, action, outcome, target_kind, target_id, source_ip, details, prev_hash, hash)
                    VALUES (@sequence, @at, @workspace, @actor, @action, @outcome, @targetKind, @targetId, @sourceIp, @details::jsonb, @previous, @hash)
                    """,
                    cancellationToken,
                    ("sequence", sequence),
                    ("at", at),
                    ("workspace", record.Tenant is { } tenant ? tenant.Value : DBNull.Value), // Spike: record.Workspace, a Guid.
                    ("actor", record.Actor is { } actor ? actor.Value : DBNull.Value), // Spike: a Guid; now the subject's text.
                    ("action", record.Action),
                    ("outcome", record.Outcome),
                    ("targetKind", (object?)record.TargetKind ?? DBNull.Value),
                    ("targetId", (object?)record.TargetId ?? DBNull.Value),
                    ("sourceIp", (object?)record.SourceAddress ?? DBNull.Value),
                    ("details", details),
                    ("previous", previous),
                    ("hash", AuditTables.HashOf(previous, sequence, at, record, details))).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

#pragma warning disable CA2100 // The statements are this class's constants; every value goes in a parameter.
    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
#pragma warning restore CA2100
}

/// <summary>Verifies the audit log.</summary>
// Spike: AuditLogReader(PlatformDbContext context) became a reader over a connection string with Npgsql; only VerifyAsync is lifted.
public sealed class AuditLogReader(string connectionString)
{
    /// <summary>Walks the chain from the start: each record's hash must be its own and carry the one before.</summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken cancellationToken)
    {
        var previous = string.Empty;
        long checkedCount = 0;
        // Spike: context.AuditEvents.AsNoTracking().OrderBy(row => row.Sequence).AsAsyncEnumerable() became RowsAsync, the same rows by Npgsql.
        await foreach (var row in RowsAsync(cancellationToken).ConfigureAwait(false))
        {
            checkedCount++;
            // Spike: WorkspaceId.FromGuid(ws) and UserId.FromGuid(actor) became TenantId.Parse and UserId.Parse of the text columns.
            var record = new AuditRecord(row.Action, row.Outcome, row.WorkspaceId is { } ws ? TenantId.Parse(ws) : null, row.Actor is { } actor ? UserId.Parse(actor) : null, row.TargetKind, row.TargetId, row.SourceIp);
            var details = AuditTables.DetailsOf(JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details));
            if (row.PrevHash != previous || row.Hash != AuditTables.HashOf(previous, row.Sequence, row.At, record, details))
            {
                return new AuditVerification(checkedCount, Intact: false, FirstBroken: row.Sequence);
            }

            previous = row.Hash;
        }

        return new AuditVerification(checkedCount, Intact: true, FirstBroken: null);
    }

    /// <summary>Every record, oldest first, as the export of the administration endpoints gives it.</summary>
    // Spike: added, in place of ExportAsync (EF Core, filtered and paged), for the independent verifier's case: the whole log, unfiltered.
    public async IAsyncEnumerable<AuditEventResponse> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var row in RowsAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return new AuditEventResponse(row.Sequence, row.At, row.Action, row.Outcome, row.WorkspaceId is { } ws ? TenantId.Parse(ws) : null,
                row.Actor is { } actor ? UserId.Parse(actor) : null, row.TargetKind, row.TargetId, row.SourceIp,
                JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details) ?? [], row.Hash);
        }
    }

    // Spike: added: what EF Core's mapping of AuditEventRow read, by Npgsql.
    private async IAsyncEnumerable<AuditEventRow> RowsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new NpgsqlCommand(
                $"SELECT sequence, at, workspace_id, actor, action, outcome, target_kind, target_id, source_ip, details::text, prev_hash, hash FROM {AuditTables.Events} ORDER BY sequence",
                connection);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        yield return new AuditEventRow(
                            reader.GetInt64(0),
                            reader.GetFieldValue<DateTimeOffset>(1),
                            reader.IsDBNull(2) ? null : reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.GetString(4),
                            reader.GetString(5),
                            reader.IsDBNull(6) ? null : reader.GetString(6),
                            reader.IsDBNull(7) ? null : reader.GetString(7),
                            reader.IsDBNull(8) ? null : reader.GetString(8),
                            reader.GetString(9),
                            reader.GetString(10),
                            reader.GetString(11));
                    }
                }
            }
        }
    }

    // Spike: Prism-RAG's AuditEventRow is an EF Core entity with uuid workspace and actor; here a record with their text.
    private sealed record AuditEventRow(long Sequence, DateTimeOffset At, string? WorkspaceId, string? Actor, string Action, string Outcome, string? TargetKind,
        string? TargetId, string? SourceIp, string Details, string PrevHash, string Hash);
}
