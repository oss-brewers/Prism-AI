using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>One versioned script of the schema.</summary>
public sealed record StudioMigrationScript(int Number, string Name, string Sql, string Checksum);

/// <summary>Applies the embedded scripts of the schema <c>prism_studio</c> (L11, section 6): in order, each in a transaction of its own that
/// also records it in <c>schema_info</c> with its checksum, under an advisory lock. A script that was applied and has changed since is refused.
/// Safe to run again. Run with the owner's connection, after the components' migrators.
/// <para>A database with no migration applied is brought to the release's schema by the baseline (T12.7), <c>Migrations/Baseline/NNNN_baseline.sql</c>:
/// the schema the scripts 1 to NNNN make, in one transaction that records each of those scripts in <c>schema_info</c> with its own name and checksum,
/// exactly as applying them one by one would. A database that has any script applied goes on script by script, so a deployed database never meets
/// the baseline, and the numbering and checksums every later run checks stay those of the scripts. <c>BaselineEqualsIncrementalTests</c> holds the
/// two schemas equal.</para></summary>
public static partial class StudioMigrator
{
    /// <summary>The schema.</summary>
    public const string Schema = "prism_studio";

    private const long AdvisoryLockKey = 0x7072_6973_6d73_7431; // "prismst1"

    [GeneratedRegex(@"\.Migrations\.(?<n>\d{4})_(?<name>[a-z0-9_]+)\.sql$")]
    private static partial Regex ScriptName();

    [GeneratedRegex(@"\.Migrations\.Baseline\.(?<n>\d{4})_baseline\.sql$")]
    private static partial Regex BaselineName();

    [GeneratedRegex(@"^-- equals: (?<hash>[0-9a-f]{64})$", RegexOptions.Multiline)]
    private static partial Regex BaselineEquals();

    /// <summary>The digest of the scripts 1 to <paramref name="count"/>: their checksums in order, hashed. A baseline names the digest of the scripts
    /// it equals, and is used only while they are those.</summary>
    internal static string Digest(IReadOnlyList<StudioMigrationScript> scripts, int count) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", scripts.Take(count).Select(s => $"{s.Number:D4}:{s.Checksum}")))));

    /// <summary>The embedded baseline, its number the last script it equals; null when there is none.</summary>
    internal static StudioMigrationScript? Baseline()
    {
        var assembly = typeof(StudioMigrator).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var match = BaselineName().Match(resource);
            if (!match.Success)
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var sql = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
            return new(int.Parse(match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), "baseline", sql,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql))));
        }

        return null;
    }

    /// <summary>Whether a baseline equals the first of the given scripts: it covers no more scripts than there are, and the digest it names is
    /// theirs.</summary>
    internal static bool Covers(StudioMigrationScript baseline, IReadOnlyList<StudioMigrationScript> scripts) =>
        baseline.Number <= scripts.Count && BaselineEquals().Match(baseline.Sql) is { Success: true } named && named.Groups["hash"].Value == Digest(scripts, baseline.Number);

    /// <summary>The embedded scripts, in order.</summary>
    public static IReadOnlyList<StudioMigrationScript> Scripts()
    {
        var assembly = typeof(StudioMigrator).Assembly;
        var scripts = new List<StudioMigrationScript>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var match = ScriptName().Match(resource);
            if (!match.Success)
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var sql = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
            var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
            scripts.Add(new(int.Parse(match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), match.Groups["name"].Value, sql, checksum));
        }

        scripts.Sort((a, b) => a.Number.CompareTo(b.Number));
        for (var i = 0; i < scripts.Count; i++)
        {
            if (scripts[i].Number != i + 1)
            {
                throw new InvalidOperationException($"The migrations of {Schema} are not numbered 1 to {scripts.Count} without a gap: {scripts[i].Number:D4}_{scripts[i].Name} is at position {i + 1}.");
            }
        }

        return scripts;
    }

    /// <summary>Applies the scripts not yet applied. Returns their names, in order.</summary>
    /// <exception cref="InvalidOperationException">An applied script's checksum differs from the embedded one.</exception>
    public static Task<IReadOnlyList<string>> MigrateAsync(string ownerConnectionString, CancellationToken ct) => MigrateAsync(ownerConnectionString, useBaseline: true, ct);

    /// <summary>Applies the scripts not yet applied; an empty database by the baseline when <paramref name="useBaseline"/> and the baseline equals
    /// the scripts, otherwise script by script.</summary>
    internal static async Task<IReadOnlyList<string>> MigrateAsync(string ownerConnectionString, bool useBaseline, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(ct);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection))
        {
            lockCommand.Parameters.AddWithValue("key", AdvisoryLockKey);
            await lockCommand.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using (var bootstrap = new NpgsqlCommand($"""
                CREATE SCHEMA IF NOT EXISTS {Schema};
                CREATE TABLE IF NOT EXISTS {Schema}.schema_info (
                    version integer PRIMARY KEY, name text NOT NULL, checksum text NOT NULL, applied_at timestamptz NOT NULL);
                """, connection))
            {
                await bootstrap.ExecuteNonQueryAsync(ct);
            }

            var applied = new Dictionary<int, string>();
            await using (var read = new NpgsqlCommand($"SELECT version, checksum FROM {Schema}.schema_info", connection))
            await using (var reader = await read.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    applied[reader.GetInt32(0)] = reader.GetString(1);
                }
            }

            var done = new List<string>();
            var scripts = Scripts();
            if (useBaseline && applied.Count == 0 && Baseline() is { } baseline && Covers(baseline, scripts))
            {
                await using var transaction = await connection.BeginTransactionAsync(ct);
                await using (var apply = new NpgsqlCommand(baseline.Sql, connection, transaction))
                {
                    await apply.ExecuteNonQueryAsync(ct);
                }

                foreach (var script in scripts.Take(baseline.Number))
                {
                    await using var record = new NpgsqlCommand($"INSERT INTO {Schema}.schema_info (version, name, checksum, applied_at) VALUES (@v, @n, @c, now())", connection, transaction);
                    record.Parameters.AddWithValue("v", script.Number);
                    record.Parameters.AddWithValue("n", script.Name);
                    record.Parameters.AddWithValue("c", script.Checksum);
                    await record.ExecuteNonQueryAsync(ct);
                    applied[script.Number] = script.Checksum;
                    done.Add($"{script.Number:D4}_{script.Name}");
                }

                await transaction.CommitAsync(ct);
            }

            foreach (var script in scripts)
            {
                if (applied.TryGetValue(script.Number, out var checksum))
                {
                    if (checksum != script.Checksum)
                    {
                        throw new InvalidOperationException($"The migration {script.Number:D4}_{script.Name} of {Schema} was applied with another content (checksum {checksum}, now {script.Checksum}). An applied migration is never changed: add a new one.");
                    }

                    continue;
                }

                await using var transaction = await connection.BeginTransactionAsync(ct);
                await using (var apply = new NpgsqlCommand(script.Sql, connection, transaction))
                {
                    await apply.ExecuteNonQueryAsync(ct);
                }

                await using (var record = new NpgsqlCommand($"INSERT INTO {Schema}.schema_info (version, name, checksum, applied_at) VALUES (@v, @n, @c, now())", connection, transaction))
                {
                    record.Parameters.AddWithValue("v", script.Number);
                    record.Parameters.AddWithValue("n", script.Name);
                    record.Parameters.AddWithValue("c", script.Checksum);
                    await record.ExecuteNonQueryAsync(ct);
                }

                await transaction.CommitAsync(ct);
                done.Add($"{script.Number:D4}_{script.Name}");
            }

            return done;
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
            unlock.Parameters.AddWithValue("key", AdvisoryLockKey);
            await unlock.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
