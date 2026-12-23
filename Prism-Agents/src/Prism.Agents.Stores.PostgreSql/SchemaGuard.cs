using System.Data.Common;
using System.Globalization;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Prism.Agents.Stores.PostgreSql.Internal;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Refuses to start against a database the stores cannot trust (design 02, section 8; STO-6; WP-3.1): a schema with no version, an older
/// version, or another major version (a newer minor version of the same major is accepted); a server outside the supported versions; and a role
/// that could weaken isolation: a superuser, a role with <c>BYPASSRLS</c>, or a member of the owner role. It checks every database the connection
/// resolver names, before the engine's own start-up check writes to the stores (both run in the host's first phase of start, in the order of
/// registration, and <c>AddPostgreSqlStores</c> registers this one first).</summary>
/// <param name="connections">The databases.</param>
/// <param name="options">The settings.</param>
public sealed class SchemaGuard(ITenantConnectionResolver connections, IOptions<PostgreSqlStoreOptions> options) : IHostedLifecycleService
{
    /// <summary>Checks every database, in the first phase of the host's start, before the engine's start-up check, which runs in the same phase and
    /// is registered after this one.</summary>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>A task that completes when every database is acceptable.</returns>
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connections);
        foreach (var database in await connections.ListDatabasesAsync(cancellationToken))
        {
            await CheckAsync(database, options.Value, cancellationToken);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Checks one database.</summary>
    /// <param name="database">The database, as the application role reaches it.</param>
    /// <param name="options">The settings: the supported server versions.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>A task that completes when the database is acceptable.</returns>
    /// <exception cref="AgentConfigurationException">The database is not acceptable; each error names its fix.</exception>
    /// <exception cref="TransientPortException">The database could not be reached.</exception>
    public static async Task CheckAsync(DbDataSource database, PostgreSqlStoreOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<ConfigurationError>();
        try
        {
            await using var connection = await PostgreSqlDatabase.AsNpgsql(database).OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT r.rolsuper, r.rolbypassrls, pg_has_role(current_user, 'prism_agents_owner', 'MEMBER'), current_user,
                    current_setting('server_version_num')::integer / 10000, to_regclass('prism_agents.schema_info') IS NOT NULL
                FROM pg_roles r WHERE r.rolname = current_user
                """, connection);
            bool super, bypass, owner, schema;
            string role;
            int server;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                await reader.ReadAsync(ct);
                (super, bypass, owner, role, server, schema) = (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetString(3), reader.GetInt32(4), reader.GetBoolean(5));
            }

            string? version = null;
            if (schema)
            {
                await using var read = new NpgsqlCommand("SELECT version FROM prism_agents.schema_info WHERE component = 'prism_agents'", connection);
                version = await read.ExecuteScalarAsync(ct) as string;
            }

            if (super || bypass || owner)
            {
                errors.Add(Error("ConnectionString",
                    $"The role '{role}' can weaken tenant isolation: it is {(super ? "a superuser" : bypass ? "a role with BYPASSRLS" : "a member of prism_agents_owner")}.",
                    "Connect with a login that is a member of prism_agents_app and has neither SUPERUSER nor BYPASSRLS, and is not a member of prism_agents_owner."));
            }

            if (server < options.MinServerVersion || server > options.MaxServerVersion)
            {
                errors.Add(Error("MaxServerVersion", $"The server is PostgreSQL {server}; the stores support {options.MinServerVersion} to {options.MaxServerVersion}.",
                    "Use a supported server, or a release of Prism-Agents that supports this one."));
            }

            if (Problem(version) is { } problem)
            {
                errors.Add(Error("ConnectionString", problem, "Run `prism-agents migrate` with the owner's connection, then start the host."));
            }
        }
        catch (PostgresException refused)
        {
            errors.Add(Error("ConnectionString", $"The role cannot read the schema prism_agents ({refused.SqlState}: {refused.MessageText}).",
                "Connect with a login that is a member of prism_agents_app, after `prism-agents migrate` has created the schema."));
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or SocketException)
        {
            throw new TransientPortException("The database of the PostgreSQL stores could not be reached at start-up, so its schema could not be checked. Check the connection string and that the database is up.", exception);
        }

        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }
    }

    // Null when the version is one this release runs against.
    internal static string? Problem(string? version)
    {
        if (version is null)
        {
            return "The database has no schema prism_agents.";
        }

        var (major, minor) = Parse(version);
        var (needMajor, needMinor) = Parse(MigrationRunner.SchemaVersion);
        return major > needMajor
            ? $"The schema prism_agents is at version {version}, of another major version than this release understands ({MigrationRunner.SchemaVersion})."
            : major < needMajor || minor < needMinor
                ? $"The schema prism_agents is at version {version}, older than this release needs ({MigrationRunner.SchemaVersion})."
                : null;
    }

    private static (int Major, int Minor) Parse(string version)
    {
        var parts = version.Split('.');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0);
    }

    private static ConfigurationError Error(string key, string message, string fix) =>
        new(AgentErrorCodes.ConfigurationInvalid, $"{PostgreSqlStoreOptions.SectionName}:{key}", message, fix);
}
