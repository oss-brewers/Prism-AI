using Npgsql;
using Prism.Studio.Migrator;
using Testcontainers.PostgreSql;
using Xunit;

namespace Prism.Studio.TestSupport;

/// <summary>A PostgreSQL server in a container, shared by the tests of a collection. Each test asks for a database of its own with
/// <see cref="CreateDatabaseAsync"/>, so that tests never see each other's rows.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    /// <summary>The image, as Prism-Agents' tests use it.</summary>
    public const string Image = "postgres:17-alpine";

    /// <summary>The login of the application role that every test database grants the components' application roles to.</summary>
    public const string AppUser = "studio_app";

    /// <summary>Its password.</summary>
    public const string AppPassword = "studio-app-test";

    // Room for the suites that give each test a database of its own (the Identity module's, T4.1).
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=400").Build();

    /// <summary>The superuser's connection string to the server's default database.</summary>
    public string ServerConnectionString => _container.GetConnectionString();

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await using var connection = new NpgsqlConnection(ServerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE ROLE {AppUser} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS", connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates an empty database and returns the owner's (superuser's) connection string to it.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ServerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>Creates a database, applies every component's migrations, and grants the application login the components' application
    /// roles. Returns the owner's and the application's connection strings.</summary>
    public async Task<(string Owner, string App)> CreateMigratedDatabaseAsync()
    {
        var owner = await CreateDatabaseAsync();
        await new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = true }.MigrateAllAsync(owner, CancellationToken.None);
        await SuiteMigrator.GrantApplicationRolesAsync(owner, AppUser, password: null, CancellationToken.None);
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = AppUser, Password = AppPassword }.ConnectionString;
        return (owner, app);
    }
}

/// <summary>The name of the collection that shares one <see cref="PostgreSqlFixture"/>. xUnit needs the collection's definition in the test
/// assembly itself, so each test project declares <c>[CollectionDefinition(PostgreSqlCollection.Name)] class … : ICollectionFixture&lt;PostgreSqlFixture&gt;</c>.</summary>
public static class PostgreSqlCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "PostgreSQL";
}
