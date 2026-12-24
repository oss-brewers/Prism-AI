using System.Globalization;
using Npgsql;
using Prism.Agents.Stores.PostgreSql;
using Testcontainers.PostgreSql;

namespace Prism.Agents.Testing;

/// <summary>A database of its own for one test host (<see cref="AgentTestHost.Builder.WithPostgreSql"/>): on a server the test names, or in a
/// PostgreSQL container that the host starts and removes. It is migrated by the owner, and the host's stores connect as a login of the runtime
/// role, as a deployment's do, so that row-level security applies.</summary>
internal sealed class PostgreSqlTestDatabase : IAsyncDisposable
{
    private readonly PostgreSqlContainer? _container;
    private readonly string _server;
    private readonly string _name;
    private readonly string _login;

    private PostgreSqlTestDatabase(PostgreSqlContainer? container, string server, string name, string login, string owner, string app)
    {
        _container = container;
        _server = server;
        _name = name;
        _login = login;
        OwnerConnectionString = owner;
        AppConnectionString = app;
    }

    /// <summary>The owner's connection to the database.</summary>
    public string OwnerConnectionString { get; }

    /// <summary>The runtime role's connection to the database.</summary>
    public string AppConnectionString { get; }

    public static async Task<PostgreSqlTestDatabase> CreateAsync(string? serverConnectionString, string image, DateTimeOffset now, CancellationToken ct)
    {
        PostgreSqlContainer? container = null;
        var server = serverConnectionString;
        if (server is null)
        {
            container = new PostgreSqlBuilder(image).Build();
            await container.StartAsync(ct);
            server = container.GetConnectionString();
        }

        try
        {
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var name = "agents_test_" + suffix;
            var login = "agents_test_app_" + suffix;
            var password = Guid.NewGuid().ToString("N");
            await ExecuteAsync(server, $"CREATE DATABASE {name}", ct);
            var owner = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
            await MigrationRunner.MigrateAsync(owner, now, ct);
            await ExecuteAsync(owner, string.Create(CultureInfo.InvariantCulture,
                $"CREATE ROLE {login} LOGIN PASSWORD '{password}' NOBYPASSRLS; GRANT prism_agents_app TO {login};"), ct);
            var app = new NpgsqlConnectionStringBuilder(owner) { Username = login, Password = password }.ConnectionString;
            return new PostgreSqlTestDatabase(container, server, name, login, owner, app);
        }
        catch
        {
            if (container is not null)
            {
                await container.DisposeAsync();
            }

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        // On a server of the test's, the database and its login go; the pool's connections are closed first.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAsync(_server, $"DROP DATABASE IF EXISTS {_name} WITH (FORCE)", CancellationToken.None);
        await ExecuteAsync(_server, $"DROP ROLE IF EXISTS {_login}", CancellationToken.None);
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }
}
