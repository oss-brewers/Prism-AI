using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.AI.Runs.InProcess;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Runs;

/// <summary>
/// One PostgreSQL container for every run test of this assembly, and a fresh database for each test or fixture that
/// asks for one, migrated as the migrator migrates it: the infrastructure's tables (the outbox among them) and the AI
/// runtime's.
/// </summary>
internal static class RunsServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var ai = ModuleContexts.AiRuntime(database))
        {
            await ai.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    /// <summary>A value of the database, read as its owner, past row-level security.</summary>
    public static async Task<object?> ScalarAsync(string database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, parameter) in parameters)
        {
            command.Parameters.AddWithValue(name, parameter);
        }

        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return value is DBNull ? null : value;
    }

    public static async Task<long> CountAsync(string database, string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAsync(database, sql, parameters).ConfigureAwait(false), CultureInfo.InvariantCulture);

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>How a replica of the tests is made.</summary>
internal sealed record ReplicaOptions
{
    public bool RunsRole { get; init; } = true;

    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan SegmentTimeLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>What the test registers before the run services: a workflow source, an observer, definitions, node factories.</summary>
    public Action<IServiceCollection>? Configure { get; init; }
}

/// <summary>
/// One process of the platform as far as runs go: persistence, tenancy, the run services, and the plugins with the
/// built-in workflow host selected and the in-memory plugin for every other port, on the test's clock. Its listener
/// and its recovery service run; several replicas on one database stand for several hosts.
/// </summary>
internal sealed class RunsReplica : IAsyncDisposable
{
    private readonly List<BackgroundService> _background;
    private bool _stopped;

    private RunsReplica(string database, ServiceProvider provider)
    {
        Database = database;
        Provider = provider;
        _background = [.. provider.GetServices<IHostedService>().Where(service => service is RunNotificationListener or RunRecoveryService).Cast<BackgroundService>()];
    }

    public string Database { get; }

    public ServiceProvider Provider { get; }

    public InProcessWorkflowHost Host => (InProcessWorkflowHost)Provider.GetRequiredService<IWorkflowHost>();

    public IWorkflowRunService Runs => Provider.GetRequiredService<IWorkflowRunService>();

    public static async Task<RunsReplica> StartAsync(string database, TimeProvider clock, string? name, ReplicaOptions? options = null)
    {
        options ??= new ReplicaOptions();
        var settings = new Dictionary<string, string?>(InMemoryPlugin.Settings, StringComparer.Ordinal)
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Plugins:Load:Enabled:1"] = InProcessWorkflowHostPlugin.PluginId,
            ["Prism:Rag:Plugins:WorkflowHost:Provider"] = InProcessWorkflowHostPlugin.ProviderKey,
            ["Prism:Rag:Plugins:WorkflowHost:Options:Replica"] = name,
            ["Prism:Rag:Plugins:WorkflowHost:Options:LeaseDuration"] = options.LeaseDuration.ToString("c", CultureInfo.InvariantCulture),
            ["Prism:Rag:Plugins:WorkflowHost:Options:PollInterval"] = options.PollInterval.ToString("c", CultureInfo.InvariantCulture),
            ["Prism:Rag:Plugins:WorkflowHost:Options:SegmentTimeLimit"] = options.SegmentTimeLimit.ToString("c", CultureInfo.InvariantCulture),
            ["Prism:Rag:Host:Roles"] = options.RunsRole ? "runs" : "ingestion",
        };
        if (name is null)
        {
            settings.Remove("Prism:Rag:Plugins:WorkflowHost:Options:Replica");
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(clock);
        services.AddHostRoles(configuration, HostKind.Worker);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        options.Configure?.Invoke(services);
        services.AddPrismRagRuns(configuration);
        services.AddPrismRagPlugins(configuration, new TestEnvironment(), PluginCatalog.FromAssemblies(typeof(InMemoryPlugin).Assembly, typeof(InProcessWorkflowHostPlugin).Assembly));
        var replica = new RunsReplica(database, services.BuildServiceProvider());
        foreach (var service in replica._background)
        {
            await service.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        foreach (var listener in replica._background.OfType<RunNotificationListener>())
        {
            await listener.Listening.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        return replica;
    }

    /// <summary>Stands for the process dying: the host stops where it is and leaves its leases, and nothing of it runs on.</summary>
    public async Task KillAsync()
    {
        Host.Kill();
        await StopAsync().ConfigureAwait(false);
        await Host.IdleAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
    }

    /// <summary>
    /// Stands for the process being asked to stop, as a host is on scale-in or a rolling update: every hosted service of
    /// the replica is stopped, the last registered first, as the generic host stops them, and nothing else is done
    /// before the container could be disposed.
    /// </summary>
    public async Task StopAsAHostAsync()
    {
        _stopped = true;
        foreach (var service in Provider.GetServices<IHostedService>().Reverse())
        {
            await service.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // The host stops and its executions end, telling the observer of what came to rest, before the container goes.
        await StopAsync().ConfigureAwait(false);
        Host.Kill();
        await Host.IdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        await Provider.DisposeAsync().ConfigureAwait(false);
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task StopAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        foreach (var service in _background)
        {
            await service.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "PrismRag.AI.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>Helpers for the run tests.</summary>
internal static class RunsTesting
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Runs work in a workspace scope.</summary>
    public static async Task<T> InAsync<T>(WorkspaceId workspace, Func<Task<T>> work)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            return await work().ConfigureAwait(false);
        }
    }

    /// <summary>Every event of an enumeration, within a patience.</summary>
    public static async Task<List<T>> AllAsync<T>(IAsyncEnumerable<T> events, TimeSpan? patience = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        limit.CancelAfter(patience ?? TimeSpan.FromSeconds(30));
        var all = new List<T>();
        await foreach (var item in events.WithCancellation(limit.Token).ConfigureAwait(false))
        {
            all.Add(item);
        }

        return all;
    }
}
