using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Infrastructure;

// Received from Prism-RAG C3.5 (2026-12-27): the hash-chained audit log of the Platform module, its writer, reader and
// table, taken out of Infrastructure/PlatformInfrastructure.cs. Prism-RAG deleted the writer and audit_events; the views
// and export arrive for Studio's audit store.

/// <summary>A row of the audit log, as it is read; it is written by SQL only, in <see cref="AuditLogWriter"/>.</summary>
internal sealed class AuditEventRow
{
    public long Sequence { get; private set; }

    public DateTimeOffset At { get; private set; }

    public Guid? WorkspaceId { get; private set; }

    public Guid? Actor { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string Outcome { get; private set; } = string.Empty;

    public string? TargetKind { get; private set; }

    public string? TargetId { get; private set; }

    public string? SourceIp { get; private set; }

    /// <summary>The details, as JSON text.</summary>
    public string Details { get; private set; } = "{}";

    public string PrevHash { get; private set; } = string.Empty;

    public string Hash { get; private set; } = string.Empty;
}

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEventRow>
{
    public void Configure(EntityTypeBuilder<AuditEventRow> builder)
    {
        // Partitioned by month and append-only: the migration creates it by SQL, so EF Core leaves it alone.
        builder.ToTable(AuditTables.Events, table => table.ExcludeFromMigrations());
        builder.HasKey(row => new { row.Sequence, row.At });
        builder.Property(row => row.Details).HasColumnType("jsonb");
    }
}

/// <summary>The audit table and the statements that keep it.</summary>
internal static class AuditTables
{
    public const string Events = "audit_events";

    /// <summary>The key of the advisory lock that puts appends in one line, so that each record chains to the one before.</summary>
    public const long ChainLock = 0x5052_4953_4155_4449; // "PRISAUDI"

    /// <summary>The hash a record carries: the SHA-256 of the previous hash and of the record's fields, as hex.</summary>
    public static string HashOf(string previous, long sequence, DateTimeOffset at, AuditRecord record, string details)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = string.Join(
            '\u001f',
            previous,
            sequence.ToString(CultureInfo.InvariantCulture),
            at.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.Workspace?.Value.ToString() ?? string.Empty,
            record.Actor?.Value.ToString() ?? string.Empty,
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
internal sealed class AuditLogWriter(PersistenceOptions options, TimeProvider timeProvider) : IAuditLog
{
    public async Task AppendAsync(AuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await ExecuteAsync(connection, transaction, PostgresDialect.Instance.AdvisoryTransactionLock("key"), cancellationToken, ("key", AuditTables.ChainLock)).ConfigureAwait(false);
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
                    ("workspace", record.Workspace is { } workspace ? workspace.Value : DBNull.Value),
                    ("actor", record.Actor is { } actor ? actor.Value : DBNull.Value),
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

/// <summary>Reads, filters, exports and verifies the audit log.</summary>
internal sealed class AuditLogReader(PlatformDbContext context)
{
    public const int MaximumPage = 200;

    public async Task<IReadOnlyList<AuditEventResponse>> ListAsync(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to, long? before, int limit, CancellationToken cancellationToken)
    {
        var rows = await Filtered(action, workspace, from, to)
            .Where(row => before == null || row.Sequence < before)
            .OrderByDescending(row => row.Sequence)
            .Take(Math.Clamp(limit, 1, MaximumPage))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(Response).ToList();
    }

    /// <summary>Every record of the filter, oldest first, read a page at a time.</summary>
    public async IAsyncEnumerable<AuditEventResponse> ExportAsync(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long after = 0;
        while (true)
        {
            var page = await Filtered(action, workspace, from, to).Where(row => row.Sequence > after).OrderBy(row => row.Sequence).Take(MaximumPage).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                yield return Response(row);
            }

            if (page.Count < MaximumPage)
            {
                yield break;
            }

            after = page[^1].Sequence;
        }
    }

    /// <summary>Walks the chain from the start: each record's hash must be its own and carry the one before.</summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken cancellationToken)
    {
        var previous = string.Empty;
        long checkedCount = 0;
        await foreach (var row in context.AuditEvents.AsNoTracking().OrderBy(row => row.Sequence).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            checkedCount++;
            var record = new AuditRecord(row.Action, row.Outcome, row.WorkspaceId is { } ws ? WorkspaceId.FromGuid(ws) : null, row.Actor is { } actor ? UserId.FromGuid(actor) : null, row.TargetKind, row.TargetId, row.SourceIp);
            var details = AuditTables.DetailsOf(JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details));
            if (row.PrevHash != previous || row.Hash != AuditTables.HashOf(previous, row.Sequence, row.At, record, details))
            {
                return new AuditVerification(checkedCount, Intact: false, FirstBroken: row.Sequence);
            }

            previous = row.Hash;
        }

        return new AuditVerification(checkedCount, Intact: true, FirstBroken: null);
    }

    private IQueryable<AuditEventRow> Filtered(string? action, WorkspaceId? workspace, DateTimeOffset? from, DateTimeOffset? to)
    {
        var rows = context.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(action))
        {
            rows = rows.Where(row => row.Action == action);
        }

        if (workspace is { } named)
        {
            var id = named.Value;
            rows = rows.Where(row => row.WorkspaceId == id);
        }

        if (from is { } start)
        {
            rows = rows.Where(row => row.At >= start);
        }

        if (to is { } end)
        {
            rows = rows.Where(row => row.At < end);
        }

        return rows;
    }

    private static AuditEventResponse Response(AuditEventRow row) =>
        new(
            row.Sequence,
            row.At,
            row.Action,
            row.Outcome,
            row.WorkspaceId is { } ws ? WorkspaceId.FromGuid(ws) : null,
            row.Actor is { } actor ? UserId.FromGuid(actor) : null,
            row.TargetKind,
            row.TargetId,
            row.SourceIp,
            JsonSerializer.Deserialize<Dictionary<string, string>>(row.Details) ?? [],
            row.Hash);
}
