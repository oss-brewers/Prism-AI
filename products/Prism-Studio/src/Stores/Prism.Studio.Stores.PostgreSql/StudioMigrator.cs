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
/// Safe to run again. Run with the owner's connection, after the components' migrators.</summary>
public static partial class StudioMigrator
{
    /// <summary>The schema.</summary>
    public const string Schema = "prism_studio";

    private const long AdvisoryLockKey = 0x7072_6973_6d73_7431; // "prismst1"

    [GeneratedRegex(@"\.Migrations\.(?<n>\d{4})_(?<name>[a-z0-9_]+)\.sql$")]
    private static partial Regex ScriptName();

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
    public static async Task<IReadOnlyList<string>> MigrateAsync(string ownerConnectionString, CancellationToken ct)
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
            foreach (var script in Scripts())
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
