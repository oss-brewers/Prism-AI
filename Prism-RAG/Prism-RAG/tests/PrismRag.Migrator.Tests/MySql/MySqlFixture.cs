using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using PrismRag.Infrastructure.Persistence;
using Testcontainers.MySql;

namespace PrismRag.Migrator.Tests.MySql;

[CollectionDefinition(Name)]
public sealed class MySqlDatabaseCollection : ICollectionFixture<MySqlFixture>
{
    public const string Name = "MySQL database";
}

/// <summary>
/// A MySQL 8.4 server in a container for the relational tier 2 (WP-10.3): a fresh database for each test that changes the
/// schema, and one database migrated once for the tests that only read the schema or write rows of their own.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    /// <summary>The image: MySQL 8.4, the long-term release the provider writes SQL for. Used in tests only, never shipped.</summary>
    public const string Image = "mysql:8.4";

    private readonly MySqlContainer _container = new MySqlBuilder(Image)
        .WithUsername("root")
        .WithPassword("prismrag-" + "test-only")
        .Build();

    private readonly SemaphoreSlim _migrating = new(1, 1);
    private string? _migrated;
    private int _databases;

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        _migrating.Dispose();
    }

    /// <summary>Creates an empty database and returns its connection string, as the owner (root).</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"test_{Interlocked.Increment(ref _databases):D4}");
        await ExecuteAsync(ConnectionStringFor("mysql"), $"CREATE DATABASE `{name}`", cancellationToken).ConfigureAwait(false);
        return ConnectionStringFor(name);
    }

    /// <summary>A database the migrator has migrated, shared by the tests that do not change its schema.</summary>
    public async Task<string> MigratedDatabaseAsync(CancellationToken cancellationToken)
    {
        await _migrating.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_migrated is null)
            {
                var database = await CreateDatabaseAsync(cancellationToken).ConfigureAwait(false);
                await Runner(database).RunAsync(new MigrationRunOptions(), cancellationToken).ConfigureAwait(false);
                _migrated = database;
            }

            return _migrated;
        }
        finally
        {
            _migrating.Release();
        }
    }

    /// <summary>A login of the server that holds the application role and nothing else, for a database; created once per name.</summary>
    public static async Task<string> ApplicationLoginAsync(string database, string user, CancellationToken cancellationToken)
    {
        var password = "app-" + "test-only";
        await ExecuteAsync(database, $"CREATE USER IF NOT EXISTS '{user}'@'%' IDENTIFIED BY '{password}'", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(database, $"GRANT `{DatabaseRoles.Application}` TO '{user}'@'%'", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(database, $"SET DEFAULT ROLE `{DatabaseRoles.Application}` TO '{user}'@'%'", cancellationToken).ConfigureAwait(false);
        return new MySqlConnectionStringBuilder(database) { UserID = user, Password = password }.ConnectionString;
    }

    /// <summary>The migrator on a MySQL database, with the seeds given.</summary>
    internal static MigrationRunner Runner(string connectionString, params ISeed[] seeds) =>
        new(connectionString, MigrationTargets.MySql(connectionString), seeds, TimeProvider.System, NullLogger<MigrationRunner>.Instance, RelationalProvider.MySql);

    /// <summary>Runs statements on a database, as given, with user variables allowed.</summary>
    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The first value a query returns, as invariant text; null for none.</summary>
    public static async Task<string?> ScalarAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = new MySqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    /// <summary>The first column of every row a query returns.</summary>
    public static async Task<List<string>> ColumnAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        }

        return values;
    }

    /// <summary>An open connection with user variables allowed, as the platform opens them.</summary>
    public static async Task<MySqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(connectionString) { AllowUserVariables = true }.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Runs a statement and returns the SQL state it failed with, or null when it succeeded.</summary>
    public static async Task<string?> SqlStateOfAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (MySqlException exception)
        {
            return exception.SqlState;
        }
    }

    private string ConnectionStringFor(string database) =>
        new MySqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString;
}
