using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>A script of the embedded migration set (design 02, section 8; ADR-008).</summary>
/// <param name="Number">Its number.</param>
/// <param name="Name">Its file name, <c>V0001__baseline.sql</c> onward.</param>
/// <param name="Sql">Its text, with line feeds.</param>
/// <param name="Checksum">The lower-case hexadecimal SHA-256 of its text.</param>
public sealed record MigrationScript(int Number, string Name, string Sql, string Checksum);

/// <summary>What a migration run did.</summary>
/// <param name="Applied">The scripts applied, in order; empty when the database was current.</param>
/// <param name="PartitionsCreated">The monthly partitions of <c>audit_records</c> created.</param>
/// <param name="Version">The schema version the database is at.</param>
public sealed record MigrationResult(IReadOnlyList<string> Applied, int PartitionsCreated, string Version);

/// <summary>Creates and upgrades the schema <c>prism_agents</c> (design 02, section 8; STO-6; WP-3.1). It connects with an owner's connection: a
/// superuser, or a login that is a member of <c>prism_agents_owner</c>. It creates the three roles when they are missing (the owner, the
/// application role and <c>prism_agents_management</c>, the role of reads across tenants: WP-9.4, R-25), then applies each pending
/// script in order, each in a transaction of its own as <c>prism_agents_owner</c> (so that the role owns every object) that also records the script's
/// checksum and moves <c>schema_info</c>; all under an advisory lock, so that two runners at once apply each script once. A script whose checksum
/// differs from the recorded one stops the run. Last, it keeps the monthly partitions of <c>audit_records</c> 24 months ahead. Safe to run again.</summary>
public static partial class MigrationRunner
{
    /// <summary>The schema version this release needs and understands, as <c>major.minor</c>.</summary>
    public const string SchemaVersion = "1.0";

    /// <summary>The component's name in <c>schema_info</c>.</summary>
    public const string Component = "prism_agents";

    /// <summary>The months of audit partitions kept ahead.</summary>
    public const int PartitionMonths = 24;

    /// <summary>The name of the owner's connection in a refusal: the command-line tool's option.</summary>
    internal const string OwnerConnection = "--connection (the owner's connection string)";

    /// <summary>How the owner's entry points allow plain text, in a refusal.</summary>
    internal const string OwnerOptIn = "pass --allow-insecure-transport (allowInsecureTransport: true) for a database on the same host only";

    private const long AdvisoryLockKey = 0x7072_6973_6d61_6731; // "prismag1"

    // The three roles exist before the first script, and the owner may create the schema. Idempotent; a race of two databases on one server is harmless.
    private const string Bootstrap = """
        DO $roles$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_agents_owner') THEN
                BEGIN
                    CREATE ROLE prism_agents_owner NOLOGIN NOBYPASSRLS;
                EXCEPTION WHEN duplicate_object THEN NULL;
                END;
            END IF;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_agents_app') THEN
                BEGIN
                    CREATE ROLE prism_agents_app NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                EXCEPTION WHEN duplicate_object THEN NULL;
                END;
            END IF;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_agents_management') THEN
                BEGIN
                    CREATE ROLE prism_agents_management NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                EXCEPTION WHEN duplicate_object THEN NULL;
                END;
            END IF;
            IF NOT has_database_privilege('prism_agents_owner', current_database(), 'CREATE') THEN
                EXECUTE format('GRANT CREATE ON DATABASE %I TO prism_agents_owner', current_database());
            END IF;
        END
        $roles$;
        """;

    [GeneratedRegex(@"^V(?<n>\d{4})__(?<name>[a-z0-9_]+)\.sql$")]
    private static partial Regex ScriptName();

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"\b(DROP\s+(TABLE|COLUMN|SCHEMA|VIEW|TYPE|FUNCTION|PROCEDURE|INDEX|POLICY|TRIGGER)\b[^;]*|RENAME\b[^;]*|ALTER\s+COLUMN\s+\w+\s+(SET\s+DATA\s+)?TYPE\b[^;]*|TRUNCATE\b[^;]*|DISABLE\s+ROW\s+LEVEL\s+SECURITY|NO\s+FORCE\s+ROW\s+LEVEL\s+SECURITY)", RegexOptions.IgnoreCase)]
    private static partial Regex DestructiveStatement();

    /// <summary>The embedded migration set, in order.</summary>
    /// <returns>The scripts.</returns>
    public static IReadOnlyList<MigrationScript> Scripts()
    {
        var assembly = typeof(MigrationRunner).Assembly;
        const string prefix = "Prism.Agents.Stores.PostgreSql.Migrations.";
        return [.. assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n =>
            {
                var file = n[prefix.Length..];
                var match = ScriptName().Match(file);
                if (!match.Success)
                {
                    throw new InvalidOperationException($"The embedded script {file} is not named V0000__name.sql.");
                }

                using var reader = new StreamReader(assembly.GetManifestResourceStream(n)!, Encoding.UTF8);
                var sql = reader.ReadToEnd().ReplaceLineEndings("\n");
                return new MigrationScript(int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture), file, sql, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql))));
            })
            .OrderBy(s => s.Number)];
    }

    /// <summary>The statements of a script that a minor release may not hold, because the release before still reads what they remove, rename or
    /// weaken (design 02, section 8: a minor release only adds). Such a change belongs to the next major version.</summary>
    /// <param name="script">The script.</param>
    /// <returns>The destructive statements; empty when the script only adds.</returns>
    public static IReadOnlyList<string> FindDestructive(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var sql = LineComment().Replace(script.Sql, string.Empty);
        return [.. DestructiveStatement().Matches(sql).Select(m => Regex.Replace(m.Value.Trim(), @"\s+", " "))];
    }

    /// <summary>The scripts a database lacks, without applying them (<c>prism-agents migrate --dry-run</c>).</summary>
    /// <param name="ownerConnectionString">An owner's connection string.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The pending scripts.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server.</exception>
    public static Task<IReadOnlyList<MigrationScript>> PendingAsync(string ownerConnectionString, CancellationToken ct) => PendingAsync(ownerConnectionString, false, ct);

    /// <summary>The scripts a database lacks, without applying them, over a connection that may be plain text when allowed.</summary>
    /// <param name="ownerConnectionString">An owner's connection string.</param>
    /// <param name="allowInsecureTransport">Permits a connection that does not ask for TLS with verification of the server (design 09, section 11),
    /// for a database on the same host only.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The pending scripts.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server, and plain text is not allowed.</exception>
    public static async Task<IReadOnlyList<MigrationScript>> PendingAsync(string ownerConnectionString, bool allowInsecureTransport, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ownerConnectionString, allowInsecureTransport, ct);
        var applied = await AppliedAsync(connection, ct);
        return [.. Scripts().Where(s => !applied.ContainsKey(s.Number))];
    }

    /// <summary>Applies every pending script, and keeps the audit partitions ahead.</summary>
    /// <param name="ownerConnectionString">An owner's connection string.</param>
    /// <param name="now">The present, for the partitions and the record of each script.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <returns>What was applied.</returns>
    /// <exception cref="InvalidOperationException">A script that was applied has changed, or the login may not act as the owner.</exception>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server.</exception>
    public static Task<MigrationResult> MigrateAsync(string ownerConnectionString, DateTimeOffset now, CancellationToken ct) =>
        MigrateAsync(ownerConnectionString, now, upTo: null, allowInsecureTransport: false, ct);

    /// <summary>Applies the pending scripts up to and including a number (<c>prism-agents migrate --to</c>), and keeps the audit partitions
    /// ahead. A script past the number is left pending; a database already past it is left as it is, since a migration is never undone.</summary>
    /// <param name="ownerConnectionString">An owner's connection string.</param>
    /// <param name="now">The present, for the partitions and the record of each script.</param>
    /// <param name="upTo">The last script to apply; every pending script when null.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <returns>What was applied.</returns>
    /// <exception cref="InvalidOperationException">A script that was applied has changed, or the login may not act as the owner.</exception>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server.</exception>
    public static Task<MigrationResult> MigrateAsync(string ownerConnectionString, DateTimeOffset now, int? upTo, CancellationToken ct) =>
        MigrateAsync(ownerConnectionString, now, upTo, allowInsecureTransport: false, ct);

    /// <summary>Applies the pending scripts up to and including a number, every pending script when it is null, over a connection that may be
    /// plain text when allowed (<c>prism-agents migrate --allow-insecure-transport</c>; WP-9.4, R-15).</summary>
    /// <param name="ownerConnectionString">An owner's connection string.</param>
    /// <param name="now">The present, for the partitions and the record of each script.</param>
    /// <param name="upTo">The last script to apply; every pending script when null.</param>
    /// <param name="allowInsecureTransport">Permits a connection that does not ask for TLS with verification of the server (design 09, section 11),
    /// for a database on the same host only.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <returns>What was applied.</returns>
    /// <exception cref="InvalidOperationException">A script that was applied has changed, or the login may not act as the owner.</exception>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server, and plain text is not allowed.</exception>
    public static async Task<MigrationResult> MigrateAsync(string ownerConnectionString, DateTimeOffset now, int? upTo, bool allowInsecureTransport, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ownerConnectionString, allowInsecureTransport, ct);
        await ExecuteAsync(connection, null, "SELECT pg_advisory_lock($1)", ct, AdvisoryLockKey);
        try
        {
            await ExecuteAsync(connection, null, Bootstrap, ct);
            await CheckOwnerAsync(connection, ct);
            var applied = await AppliedAsync(connection, ct);
            var done = new List<string>();
            foreach (var script in Scripts().Where(s => upTo is not { } last || s.Number <= last))
            {
                if (applied.TryGetValue(script.Number, out var checksum))
                {
                    if (!string.Equals(checksum, script.Checksum, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"The migration script {script.Name} was changed after it was applied (checksum {checksum[..12]} in the database, {script.Checksum[..12]} in the package). A released script is immutable: restore it, and add a new script.");
                    }

                    continue;
                }

                await using var transaction = await connection.BeginTransactionAsync(ct);
                await ExecuteAsync(connection, transaction, "SET LOCAL ROLE prism_agents_owner", ct);
                await ExecuteAsync(connection, transaction, script.Sql, ct);
                await ExecuteAsync(connection, transaction, "INSERT INTO prism_agents.schema_history (script, name, checksum, applied_at, applied_by) VALUES ($1, $2, $3, $4, session_user)",
                    ct, script.Number, script.Name, script.Checksum, now.UtcDateTime);
                await ExecuteAsync(connection, transaction, """
                    INSERT INTO prism_agents.schema_info (component, version, script, applied_at, applied_by) VALUES ($1, $2, $3, $4, session_user)
                    ON CONFLICT (component) DO UPDATE SET version = EXCLUDED.version, script = EXCLUDED.script, applied_at = EXCLUDED.applied_at, applied_by = EXCLUDED.applied_by
                    """, ct, Component, SchemaVersion, script.Number, now.UtcDateTime);
                await transaction.CommitAsync(ct);
                done.Add(script.Name);
            }

            int created;
            await using (var transaction = await connection.BeginTransactionAsync(ct))
            {
                await ExecuteAsync(connection, transaction, "SET LOCAL ROLE prism_agents_owner", ct);
                await using var partitions = new NpgsqlCommand("SELECT prism_agents.ensure_audit_partitions($1, $2)", connection, transaction);
                partitions.Parameters.Add(new NpgsqlParameter { Value = DateOnly.FromDateTime(now.UtcDateTime) });
                partitions.Parameters.Add(new NpgsqlParameter { Value = PartitionMonths });
                created = Convert.ToInt32(await partitions.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                await transaction.CommitAsync(ct);
            }

            return new MigrationResult(done, created, SchemaVersion);
        }
        finally
        {
            await ExecuteAsync(connection, null, "SELECT pg_advisory_unlock($1)", CancellationToken.None, AdvisoryLockKey);
        }
    }

    private static async Task<NpgsqlConnection> OpenAsync(string ownerConnectionString, bool allowInsecureTransport, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        PostgreSqlStoreOptionsValidator.RequireTls(OwnerConnection, ownerConnectionString, allowInsecureTransport, OwnerOptIn);
        var connection = new NpgsqlConnection(ownerConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task CheckOwnerAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT rolsuper OR pg_has_role(current_user, 'prism_agents_owner', 'MEMBER') FROM pg_roles WHERE rolname = current_user", connection);
        if (await command.ExecuteScalarAsync(ct) is not true)
        {
            throw new InvalidOperationException(
                "The login of the migration is neither a superuser nor a member of prism_agents_owner. Connect as the owner: GRANT prism_agents_owner TO <login>, as a superuser, once.");
        }
    }

    private static async Task<Dictionary<int, string>> AppliedAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var exists = new NpgsqlCommand("SELECT to_regclass('prism_agents.schema_history') IS NOT NULL", connection);
        if (await exists.ExecuteScalarAsync(ct) is not true)
        {
            return [];
        }

        var applied = new Dictionary<int, string>();
        await using var command = new NpgsqlCommand("SELECT script, checksum FROM prism_agents.schema_history", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            applied[reader.GetInt32(0)] = reader.GetString(1);
        }

        return applied;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken ct, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await command.ExecuteNonQueryAsync(ct);
    }
}
