using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>What a purge did to one tenant's chain.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="AnchorSequence">The sequence of the last record removed, which is the chain's anchor now.</param>
/// <param name="AnchorHash">That record's hash, in lower-case hexadecimal.</param>
/// <param name="Removed">The records removed.</param>
public sealed record AuditPurgeResult(TenantId Tenant, long AnchorSequence, string AnchorHash, long Removed);

/// <summary>What a purge did.</summary>
/// <param name="Cutoff">The first day of the month before which records were removed.</param>
/// <param name="Tenants">The tenants whose chains lost records; a tenant with nothing older than the cutoff is not listed.</param>
/// <param name="PartitionsDropped">The monthly partitions of <c>audit_records</c> dropped, once empty.</param>
public sealed record AuditPurgeSummary(DateTimeOffset Cutoff, IReadOnlyList<AuditPurgeResult> Tenants, IReadOnlyList<string> PartitionsDropped);

/// <summary>The purge of audit records past their retention (design 09, section 8.2; design 02, section 10; <c>prism-agents audit purge</c>). It
/// runs under the owner role, which alone may delete an audit record, and removes whole months: every record older than the first day of the
/// cutoff's month, and with it every earlier record of the same chain, so that what is left links to the anchor that the purge writes for the
/// tenant (<c>prism_agents.purge_audit</c>). Verification then starts from the anchor, and a purge does not look like tampering. A purge of every
/// tenant also drops the monthly partitions that it emptied; a purge of one tenant, for a tenant's shorter retention, deletes its rows only.</summary>
public static partial class PostgreSqlAuditMaintenance
{
    [GeneratedRegex(@"^audit_records_y(?<y>\d{4})m(?<m>\d{2})$")]
    private static partial Regex PartitionName();

    /// <summary>The first instant of the month of a time, in UTC: a purge removes whole months.</summary>
    /// <param name="before">The time.</param>
    /// <returns>The first day of its month, at midnight UTC.</returns>
    public static DateTimeOffset MonthOf(DateTimeOffset before)
    {
        var utc = before.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Removes the audit records older than the month of <paramref name="before"/>, for one tenant or for every tenant, and writes the
    /// anchor of each chain that lost records.</summary>
    /// <param name="ownerConnectionString">An owner's connection string: a superuser, or a login that is a member of <c>prism_agents_owner</c>.</param>
    /// <param name="before">Records older than the first day of this time's month are removed.</param>
    /// <param name="tenant">The one tenant to purge; every tenant when null.</param>
    /// <param name="ct">Cancels the purge; a tenant whose purge committed stays purged.</param>
    /// <returns>What was removed.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server.</exception>
    public static Task<AuditPurgeSummary> PurgeAsync(string ownerConnectionString, DateTimeOffset before, TenantId? tenant, CancellationToken ct) =>
        PurgeAsync(ownerConnectionString, before, tenant, allowInsecureTransport: false, ct);

    /// <summary>Removes the audit records older than the month of <paramref name="before"/>, over a connection that may be plain text when allowed
    /// (<c>prism-agents audit purge --allow-insecure-transport</c>; WP-9.4, R-15).</summary>
    /// <param name="ownerConnectionString">An owner's connection string: a superuser, or a login that is a member of <c>prism_agents_owner</c>.</param>
    /// <param name="before">Records older than the first day of this time's month are removed.</param>
    /// <param name="tenant">The one tenant to purge; every tenant when null.</param>
    /// <param name="allowInsecureTransport">Permits a connection that does not ask for TLS with verification of the server, for a database on the
    /// same host only.</param>
    /// <param name="ct">Cancels the purge; a tenant whose purge committed stays purged.</param>
    /// <returns>What was removed.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server, and plain text is not allowed.</exception>
    public static async Task<AuditPurgeSummary> PurgeAsync(string ownerConnectionString, DateTimeOffset before, TenantId? tenant, bool allowInsecureTransport, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        PostgreSqlStoreOptionsValidator.RequireTls(MigrationRunner.OwnerConnection, ownerConnectionString, allowInsecureTransport, MigrationRunner.OwnerOptIn);
        var cutoff = MonthOf(before);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(ct);
        var tenants = tenant is { } one ? [one.Value] : await TenantsAsync(connection, ct);
        var results = new List<AuditPurgeResult>();
        foreach (var id in tenants)
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await OwnerAsync(connection, transaction, ct);
            await using var purge = new NpgsqlCommand("SELECT anchor_sequence, anchor_hash, removed FROM prism_agents.purge_audit($1, $2)", connection, transaction);
            purge.Parameters.Add(new NpgsqlParameter { Value = id });
            purge.Parameters.Add(new NpgsqlParameter { Value = cutoff.UtcDateTime });
            await using (var reader = await purge.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    results.Add(new AuditPurgeResult(new TenantId(id), reader.GetInt64(0), Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(1)), reader.GetInt64(2)));
                }
            }

            await transaction.CommitAsync(ct);
        }

        var dropped = tenant is null ? await DropEmptyMonthsAsync(connection, cutoff, ct) : [];
        return new AuditPurgeSummary(cutoff, results, dropped);
    }

    private static async Task<List<string>> TenantsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await OwnerAsync(connection, transaction, ct);
        var tenants = new List<string>();
        await using (var command = new NpgsqlCommand("SELECT t FROM prism_agents.audit_tenants() AS t", connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                tenants.Add(reader.GetString(0));
            }
        }

        await transaction.CommitAsync(ct);
        return tenants;
    }

    // The monthly partitions that end on or before the cutoff and hold no row are dropped: the months a purge of every tenant emptied.
    private static async Task<List<string>> DropEmptyMonthsAsync(NpgsqlConnection connection, DateTimeOffset cutoff, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await OwnerAsync(connection, transaction, ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.scope', 'system', true)", connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(ct);
        }

        var names = new List<string>();
        await using (var list = new NpgsqlCommand("""
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid JOIN pg_class p ON p.oid = i.inhparent
            JOIN pg_namespace n ON n.oid = p.relnamespace WHERE n.nspname = 'prism_agents' AND p.relname = 'audit_records' ORDER BY c.relname
            """, connection, transaction))
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                names.Add(reader.GetString(0));
            }
        }

        var dropped = new List<string>();
        foreach (var name in names)
        {
            var match = PartitionName().Match(name);
            if (!match.Success)
            {
                continue;
            }

            var month = new DateTimeOffset(int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture),
                1, 0, 0, 0, TimeSpan.Zero);
            if (month.AddMonths(1) > cutoff)
            {
                continue;
            }

            await using var empty = new NpgsqlCommand($"SELECT NOT EXISTS (SELECT 1 FROM prism_agents.\"{name}\")", connection, transaction);
            if (await empty.ExecuteScalarAsync(ct) is true)
            {
                await using var drop = new NpgsqlCommand($"DROP TABLE prism_agents.\"{name}\"", connection, transaction);
                await drop.ExecuteNonQueryAsync(ct);
                dropped.Add(name);
            }
        }

        await transaction.CommitAsync(ct);
        return dropped;
    }

    private static async Task OwnerAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var role = new NpgsqlCommand("SET LOCAL ROLE prism_agents_owner", connection, transaction);
        await role.ExecuteNonQueryAsync(ct);
    }
}
