using PrismRag.Abstractions.Operations;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Api;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Testing.ApiHost;

/// <summary>How an <see cref="ApiTestHost"/> runs.</summary>
public sealed class ApiTestHostOptions
{
    /// <summary>
    /// Listen on a port of this machine, in the Development environment, so that a browser can reach it over plain
    /// HTTP. Otherwise the host runs on a test server, reached through <see cref="ApiTestHost.CreateHandler"/>.
    /// </summary>
    public bool OnPort { get; init; }

    /// <summary>The folder of a built web client for the host to serve; none when not given.</summary>
    public string? WebRoot { get; init; }

    /// <summary>Configuration to add, such as a registration mode.</summary>
    public IReadOnlyDictionary<string, string?> Settings { get; init; } = new Dictionary<string, string?>();

    /// <summary>Assemblies of plugins to offer besides the in-memory one, which settings then enable and select.</summary>
    public IReadOnlyList<System.Reflection.Assembly> Plugins { get; init; } = [];

    /// <summary>Changes the builder after the host's own registrations, such as a log sink a test reads.</summary>
    public Action<WebApplicationBuilder>? Configure { get; init; }

    /// <summary>
    /// Use the PostgreSQL search store on the host's database, with its schema installed as the migrator installs it,
    /// instead of the in-memory one.
    /// </summary>
    public bool PostgresSearch { get; init; }

    /// <summary>
    /// A database another host made and migrated, to start on instead of a new one: one more replica of the same
    /// deployment, or the deployment started again after all its hosts stopped.
    /// </summary>
    public string? Database { get; init; }

    /// <summary>
    /// The schemas of plugins to install on a new database after the platform's own, each script recorded as the
    /// migrator records it, such as the Prism Workflow host's.
    /// </summary>
    public IReadOnlyList<PluginSchema> PluginSchemas { get; init; } = [];
}

/// <summary>
/// The API host as production builds it, with the in-memory plugin and its own PostgreSQL database, migrated as the
/// migrator migrates it. Registration is open, no email is sent (so an invitation hands its link to the inviter), the
/// bootstrap code is <see cref="BootstrapCode"/>, and the rate limits are raised, as an operator would, for suites that
/// sign many users in from one address.
/// </summary>
public sealed class ApiTestHost : IAsyncDisposable
{
    /// <summary>The one-time code the host is given, to create the platform administrator.</summary>
    public const string BootstrapCode = "api-test-host-bootstrap-code";

    /// <summary>A password the host accepts.</summary>
    public const string Password = "a long enough passphrase";

    private static readonly SemaphoreSlim _firstMigration = new(1, 1);
    private static volatile bool _modelsMade;

    private string? _contentRoot;

    private ApiTestHost(WebApplication app, string database, Uri address)
    {
        App = app;
        Database = database;
        Address = address;
    }

    /// <summary>The running host.</summary>
    public WebApplication App { get; }

    /// <summary>The connection string of the host's database.</summary>
    public string Database { get; }

    /// <summary>The address to call: <c>https://localhost</c> on a test server, <c>http://localhost:port</c> on a port.</summary>
    public Uri Address { get; }

    /// <summary>Migrates a new database and starts the host on it.</summary>
    /// <param name="server">The PostgreSQL server to make the database on.</param>
    /// <param name="options">How the host runs.</param>
    /// <param name="cancellationToken">Stops the start.</param>
    /// <returns>The started host; dispose of it to stop it.</returns>
    public static async Task<ApiTestHost> StartAsync(PostgresFixture server, ApiTestHostOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        options ??= new ApiTestHostOptions();
        var database = options.Database;
        if (database is null)
        {
            database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            await MigrateInTurnAsync(database, cancellationToken).ConfigureAwait(false);
        }

        if (options.PostgresSearch && options.Database is null)
        {
            await InstallPostgresSearchAsync(database, cancellationToken).ConfigureAwait(false);
        }

        if (options.Database is null)
        {
            foreach (var schema in options.PluginSchemas)
            {
                await InstallPluginSchemaAsync(database, schema, cancellationToken).ConfigureAwait(false);
            }
        }

        // On a port the host runs as Development, to accept plain HTTP; an empty content root of its own keeps it from
        // reading the Development settings of the API project, which the build copies beside the tests.
        var contentRoot = options.OnPort ? Directory.CreateTempSubdirectory("prismrag-host-").FullName : null;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = options.OnPort ? Environments.Development : "Test",
            ContentRootPath = contentRoot,
            WebRootPath = options.WebRoot,
        });
        Uri address;
        if (options.OnPort)
        {
            address = new Uri($"http://localhost:{FreePort()}");
            builder.WebHost.UseUrls(address.ToString());
        }
        else
        {
            address = new Uri("https://localhost");
            builder.WebHost.UseTestServer();
        }

        builder.Configuration.AddInMemoryCollection(InMemoryPlugin.Settings);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Identity:Registration"] = "Open",
            ["Prism:Rag:Identity:BootstrapCode"] = BootstrapCode,
        });
        if (options.PostgresSearch)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Prism:Rag:Plugins:Load:Enabled:20"] = "search.postgres",
                ["Prism:Rag:Plugins:SearchIndex:Provider"] = "postgres",
                ["Prism:Rag:Plugins:Catalogue:search.postgres:ConnectionString"] = database,
            });
        }

        builder.Configuration.AddInMemoryCollection(options.Settings);
        builder.AddPrismRagApi(PluginCatalog.FromAssemblies([typeof(InMemoryPlugin).Assembly, .. options.Plugins, .. (options.PostgresSearch ? new[] { typeof(PrismRag.Plugins.Search.Postgres.SearchPostgresPlugin).Assembly } : [])]));
        options.Configure?.Invoke(builder);
        var host = new ApiTestHost(builder.Build(), database, address) { _contentRoot = contentRoot };
        try
        {
            await host.RunAsync(cancellationToken).ConfigureAwait(false);
            return host;
        }
        catch
        {
            // The caller gets no host to dispose of, and what a half-started one holds would stay for the life of the test
            // process. Its watchers of configuration files did, in a mutation run, until no host could start (D-R1-83).
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        App.UsePrismRagApi();
        await App.StartAsync(cancellationToken).ConfigureAwait(false);

        var settings = App.Services.GetRequiredService<ISettings>();
        foreach (var limit in new[] { ApiSettings.AuthenticationPerMinute, ApiSettings.ManagementPerMinute, ApiSettings.InferencePerMinute, ApiSettings.InferenceConcurrencyPerWorkspace, ApiSettings.UploadConcurrencyPerWorkspace })
        {
            var raised = await settings.SetAsync(limit, 1_000_000, null, cancellationToken).ConfigureAwait(false);
            if (raised.IsFailure)
            {
                throw new InvalidOperationException($"The rate limit could not be raised: {raised.Error.Code}: {raised.Error.Message}");
            }
        }
    }

    /// <summary>A handler that sends requests to the host: into the test server, or over the network to its port.</summary>
    public HttpMessageHandler CreateHandler() => App.Services.GetRequiredService<IServer>() is TestServer test
        ? test.CreateHandler()
        : new SocketsHttpHandler { UseCookies = false };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await App.DisposeAsync().ConfigureAwait(false);
            NpgsqlConnection.ClearAllPools();
            if (_contentRoot is not null)
            {
                Directory.Delete(_contentRoot, recursive: true);
            }
        }
    }

    // The application role the search store takes, and the plugin's functions, as the migrator installs them.
    private static async Task InstallPostgresSearchAsync(string database, CancellationToken cancellationToken)
    {
        var connection = new Npgsql.NpgsqlConnection(database);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            string[] statements =
            [
                """
                DO $role$
                BEGIN
                    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'prismrag_app') THEN
                        CREATE ROLE prismrag_app NOLOGIN;
                    END IF;
                EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
                END
                $role$;
                GRANT USAGE ON SCHEMA public TO prismrag_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO prismrag_app;
                """,
                .. PrismRag.Plugins.Search.Postgres.SearchPostgresSchema.Schema.Scripts.Select(script => script.Sql),
            ];
            foreach (var sql in statements)
            {
                var command = new Npgsql.NpgsqlCommand(sql, connection);
                await using (command.ConfigureAwait(false))
                {
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    // A plugin's scripts in order, each in a transaction with its record in the component's history table.
    private static async Task InstallPluginSchemaAsync(string database, PluginSchema schema, CancellationToken cancellationToken)
    {
        var history = MigrationsHistory.TableFor(schema.Component);
        var connection = new NpgsqlConnection(database);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var create = new NpgsqlCommand($"CREATE TABLE IF NOT EXISTS \"{history}\" (migration_id varchar(150) PRIMARY KEY, product_version varchar(32) NOT NULL)", connection);
            await using (create.ConfigureAwait(false))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var script in schema.Scripts)
            {
                var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var apply = new NpgsqlCommand(script.Sql, connection, transaction);
                    await using (apply.ConfigureAwait(false))
                    {
                        await apply.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    var record = new NpgsqlCommand($"INSERT INTO \"{history}\" (migration_id, product_version) VALUES (@id, 'plugin')", connection, transaction);
                    await using (record.ConfigureAwait(false))
                    {
                        record.Parameters.AddWithValue("id", script.Id);
                        await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    // The first host of a process migrates alone: EF Core makes each context's design-time model on its first use and
    // shares it, and hosts that migrated side by side met one that another was still making (D-R1-96). Once every model is
    // there, hosts migrate side by side.
    private static async Task MigrateInTurnAsync(string database, CancellationToken cancellationToken)
    {
        if (!_modelsMade)
        {
            await _firstMigration.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_modelsMade)
                {
                    await MigrateAsync(database, cancellationToken).ConfigureAwait(false);
                    _modelsMade = true;
                    return;
                }
            }
            finally
            {
                _firstMigration.Release();
            }
        }

        await MigrateAsync(database, cancellationToken).ConfigureAwait(false);
    }

    private static async Task MigrateAsync(string database, CancellationToken cancellationToken)
    {
        var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options);
        await using (infrastructure.ConfigureAwait(false))
        {
            await infrastructure.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var identity = ModuleContexts.Identity(database);
        await using (identity.ConfigureAwait(false))
        {
            await identity.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var platform = ModuleContexts.Platform(database);
        await using (platform.ConfigureAwait(false))
        {
            await platform.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var models = ModuleContexts.Models(database);
        await using (models.ConfigureAwait(false))
        {
            await models.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var knowledge = ModuleContexts.Knowledge(database);
        await using (knowledge.ConfigureAwait(false))
        {
            await knowledge.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var ai = ModuleContexts.AiRuntime(database);
        await using (ai.ConfigureAwait(false))
        {
            await ai.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var ingestion = ModuleContexts.Ingestion(database);
        await using (ingestion.ConfigureAwait(false))
        {
            await ingestion.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var conversations = ModuleContexts.Conversations(database);
        await using (conversations.ConfigureAwait(false))
        {
            await conversations.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var agents = ModuleContexts.Agents(database);
        await using (agents.ConfigureAwait(false))
        {
            await agents.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var compilation = ModuleContexts.Compilation(database);
        await using (compilation.ConfigureAwait(false))
        {
            await compilation.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var memory = ModuleContexts.Memory(database);
        await using (memory.ConfigureAwait(false))
        {
            await memory.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var retrieval = ModuleContexts.Retrieval(database);
        await using (retrieval.ConfigureAwait(false))
        {
            await retrieval.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var connectors = ModuleContexts.Connectors(database);
        await using (connectors.ConfigureAwait(false))
        {
            await connectors.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        var channels = ModuleContexts.Channels(database);
        await using (channels.ConfigureAwait(false))
        {
            await channels.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        await ModuleContexts.SeedAgentTemplatesAsync(database, cancellationToken).ConfigureAwait(false);

        var connection = new NpgsqlConnection(database);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var record = new NpgsqlCommand("INSERT INTO schema_info VALUES ('relational', @version, now())", connection);
            await using (record.ConfigureAwait(false))
            {
                record.Parameters.AddWithValue("version", RelationalSchema.Current.ToString());
                await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Kestrel cannot bind localhost to port 0, so a free port is found first.
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
