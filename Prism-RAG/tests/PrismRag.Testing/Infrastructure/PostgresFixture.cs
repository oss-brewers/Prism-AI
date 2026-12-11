using System.Data.Common;
using System.Globalization;
using Testcontainers.PostgreSql;
using Xunit;

namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// A PostgreSQL server with <c>pgvector</c> in a container, started once for a test class or collection. It
/// prepares a template database once (the extension, and whatever <see cref="MigrateTemplateAsync"/> adds),
/// and every test class then gets a database of its own as a copy of that template, which takes
/// milliseconds where running the migrations again would take seconds.
/// </summary>
public class PostgresFixture : IAsyncLifetime
{
    /// <summary>The image the fixture runs: PostgreSQL 17 with <c>pgvector</c>.</summary>
    public const string DefaultImage = "pgvector/pgvector:pg17";

    private const string TemplateDatabase = "prismrag_template";
    private const string User = "prismrag";

    private readonly PostgreSqlContainer _container;
    private int _databases;

    /// <summary>Creates the fixture. Nothing is started until xUnit initialises it.</summary>
    public PostgresFixture()
        : this(DefaultImage)
    {
    }

    /// <summary>Creates the fixture on another image, for a test of another server version.</summary>
    protected PostgresFixture(string image)
        : this(image, builder => builder)
    {
    }

    /// <summary>
    /// Creates the fixture on an image, with the container's settings changed, such as a name, a label or a memory
    /// limit for a load run.
    /// </summary>
    protected PostgresFixture(string image, Func<PostgreSqlBuilder, PostgreSqlBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _container = configure(new PostgreSqlBuilder(image).WithDatabase("postgres").WithUsername(User).WithPassword("prismrag-test-only")

            // A test assembly runs many hosts side by side on one server, each with its pools; the default of 100 ran out,
            // and 300 did too once the security tests kept 49 hosts at once, each with three listeners and its pool (2026-12-11).
            .WithCommand("-c", "max_connections=500"))
            .Build();
    }

    /// <summary>The connection string of the template database. Tests use <see cref="CreateDatabaseAsync"/> and not this.</summary>
    public string TemplateConnectionString => ConnectionStringFor(TemplateDatabase);

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync().ConfigureAwait(false);
        await ExecuteAsync("postgres", $"CREATE DATABASE \"{TemplateDatabase}\"", CancellationToken.None).ConfigureAwait(false);
        await ExecuteAsync(TemplateDatabase, "CREATE EXTENSION IF NOT EXISTS vector", CancellationToken.None).ConfigureAwait(false);
        await MigrateTemplateAsync(TemplateConnectionString, CancellationToken.None).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Creates a new database as a copy of the template and returns its connection string. A name is made
    /// up unless one is given; a given name must be a lower-case identifier.
    /// </summary>
    public async Task<string> CreateDatabaseAsync(string? name = null, CancellationToken cancellationToken = default)
    {
        name ??= string.Create(CultureInfo.InvariantCulture, $"test_{Interlocked.Increment(ref _databases):D4}");
        if (name.Length is 0 or > 63 || !name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
        {
            throw new ArgumentException("A database name holds lower-case letters, digits and underscores only, 63 at most.", nameof(name));
        }

        await ExecuteAsync("postgres", $"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"", cancellationToken).ConfigureAwait(false);
        return ConnectionStringFor(name);
    }

    /// <summary>
    /// Runs SQL in a database of the server and returns what it printed, one row per line with the columns
    /// separated by a bar. For set-up and for assertions in tests of code that has no data access of its own.
    /// </summary>
    /// <exception cref="InvalidOperationException">The statement failed. The message holds what the server said.</exception>
    public async Task<string> ExecuteAsync(string database, string sql, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        var result = await _container
            .ExecAsync(["psql", "--username", User, "--dbname", database, "--no-align", "--tuples-only", "--set", "ON_ERROR_STOP=1", "--command", sql], cancellationToken)
            .ConfigureAwait(false);

        return result.ExitCode == 0
            ? result.Stdout.Trim()
            : throw new InvalidOperationException($"The statement failed in the database '{database}': {result.Stderr.Trim()}");
    }

    /// <summary>
    /// Prepares the template database. The default does nothing beyond the extension; a fixture of a module
    /// overrides it to apply that module's migrations once.
    /// </summary>
    protected virtual Task MigrateTemplateAsync(string connectionString, CancellationToken cancellationToken) => Task.CompletedTask;

    private string ConnectionStringFor(string database)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = _container.GetConnectionString() };
        builder["Database"] = database;
        return builder.ConnectionString;
    }
}
