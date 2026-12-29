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
    public async ValueTask DisposeAsync()
    {
        _templateGate.Dispose();
        await _container.DisposeAsync();
    }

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

    /// <summary>The schema of one database as <c>pg_dump --schema-only --no-owner</c> writes it, run in the container (T12.7: the baseline of Studio's
    /// migrations is made from it, and compared by it).</summary>
    public async Task<string> DumpSchemaAsync(string connectionString, string schema, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var result = await _container.ExecAsync(
            ["pg_dump", "--username", builder.Username!, "--dbname", builder.Database!, "--schema-only", "--no-owner", "--schema", schema], ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"pg_dump failed ({result.ExitCode}): {result.Stderr}");
        }

        return result.Stdout.ReplaceLineEndings("\n");
    }

    // The suite's migrations run once per server, into a template; each test's database is a copy of it (CREATE DATABASE … TEMPLATE), which
    // takes a fraction of the time that running every component's migrations again takes.
    private readonly SemaphoreSlim _templateGate = new(1, 1);
    private string? _template;

    /// <summary>Creates a database with every component's migrations applied, and grants the application login the components' application
    /// roles. The database is a copy of a template that is migrated once per server. Returns the owner's and the application's connection
    /// strings.</summary>
    public async Task<(string Owner, string App)> CreateMigratedDatabaseAsync()
    {
        var template = await TemplateAsync();
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ServerConnectionString))
        {
            await connection.OpenAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {name} TEMPLATE {template}", connection))
            {
                await create.ExecuteNonQueryAsync();
            }

            // A copy takes the template's contents but not its grants on the database itself (the Agents migration grants CREATE on it).
            foreach (var (privilege, grantee) in await DatabaseGrantsAsync(connection, template))
            {
                await using var command = new NpgsqlCommand($"GRANT {privilege} ON DATABASE {name} TO {grantee}", connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        var owner = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name }.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = AppUser, Password = AppPassword }.ConnectionString;
        return (owner, app);
    }

    private async Task<string> TemplateAsync()
    {
        if (_template is { } ready)
        {
            return ready;
        }

        await _templateGate.WaitAsync();
        try
        {
            if (_template is { } made)
            {
                return made;
            }

            var name = "tpl_" + Guid.NewGuid().ToString("N");
            await using (var connection = new NpgsqlConnection(ServerConnectionString))
            {
                await connection.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
                await create.ExecuteNonQueryAsync();
            }

            // Without pooling, so that no idle connection to the template is left open: a database with a session cannot be copied.
            var owner = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name, Pooling = false }.ConnectionString;
            await new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = true }.MigrateAllAsync(owner, CancellationToken.None);
            await SuiteMigrator.GrantApplicationRolesAsync(owner, AppUser, password: null, CancellationToken.None);

            await using (var connection = new NpgsqlConnection(ServerConnectionString))
            {
                await connection.OpenAsync();
                await using var close = new NpgsqlCommand(
                    $"ALTER DATABASE {name} WITH IS_TEMPLATE true ALLOW_CONNECTIONS false; " +
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}' AND pid <> pg_backend_pid();",
                    connection);
                await close.ExecuteNonQueryAsync();
            }

            _template = name;
            return name;
        }
        finally
        {
            _templateGate.Release();
        }
    }

    private static async Task<List<(string Privilege, string Grantee)>> DatabaseGrantsAsync(NpgsqlConnection connection, string database)
    {
        const string sql = """
            SELECT a.privilege_type, r.rolname
            FROM pg_database d, aclexplode(d.datacl) a JOIN pg_roles r ON r.oid = a.grantee
            WHERE d.datname = @name AND a.grantee <> d.datdba
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("name", database);
        var grants = new List<(string, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            grants.Add((reader.GetString(0), reader.GetString(1)));
        }

        return grants;
    }
}

/// <summary>The name of the collection that shares one <see cref="PostgreSqlFixture"/>. xUnit needs the collection's definition in the test
/// assembly itself, so each test project declares <c>[CollectionDefinition(PostgreSqlCollection.Name)] class … : ICollectionFixture&lt;PostgreSqlFixture&gt;</c>.</summary>
public static class PostgreSqlCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "PostgreSQL";
}
