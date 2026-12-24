using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;
using PrismRag.LoadTests.Harness;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Plugins.Search.Elasticsearch;
using PrismRag.Plugins.Search.OpenSearch;
using PrismRag.Plugins.Search.Postgres;
using PrismRag.Plugins.Search.Qdrant;
using PrismRag.Testing.Infrastructure;
using Testcontainers.PostgreSql;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// A search store of a scale run: the plugin as a host loads it (configuration alone selects it), the store's own
/// infrastructure objects counted, and its server: a container of the run's own, named <c>prismrag-scale-…</c> with the
/// label <c>prismrag.test=scale</c> and the profile's memory limit, or a server of a dedicated environment the variable
/// <c>PRISMRAG_SCALE_&lt;STORE&gt;</c> names (a connection string for PostgreSQL, whose database the migrator prepared; an
/// address for the others; Qdrant's REST address in <c>PRISMRAG_SCALE_QDRANT_HTTP</c>).
/// </summary>
public abstract class ScaleStore : IAsyncDisposable
{
    private ServiceProvider? _services;

    /// <summary>The store's key: <c>postgres</c>, <c>qdrant</c>, <c>elasticsearch</c> or <c>opensearch</c>.</summary>
    public abstract string Key { get; }

    /// <summary>The store, as the platform resolves it.</summary>
    public ISearchIndexProvider Provider { get; private set; } = null!;

    /// <summary>What the run's report says of the server: its image or address, memory and the plugin's settings.</summary>
    public IDictionary<string, string> Description { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// How long <see cref="SettleAsync"/> waits for a store that indexes in the background (Qdrant's optimiser) before the
    /// run searches it as it is; the report says whether it had finished.
    /// </summary>
    public TimeSpan SettleLimit { get; private set; } = TimeSpan.FromHours(3);

    /// <summary>The container, when the run started one.</summary>
    protected string? ContainerName { get; set; }

    /// <summary>The folder of the container that holds the store's data.</summary>
    protected abstract string DataFolder { get; }

    /// <summary>A client of the host's factory, for the store's own REST interface.</summary>
    protected HttpClient Http(Uri address)
    {
        var client = _services!.GetRequiredService<IHttpClientFactory>().CreateClient("scale");
        client.BaseAddress = address;
        client.Timeout = TimeSpan.FromMinutes(10);
        return client;
    }

    /// <summary>Starts the store the key names, for the profile.</summary>
    /// <exception cref="ArgumentException">The key is not a store.</exception>
    public static async Task<ScaleStore> StartAsync(string key, ScaleProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ScaleStore store = key switch
        {
            "postgres" => new PostgresScaleStore(),
            "qdrant" => new QdrantScaleStore(),
            "elasticsearch" => new EngineScaleStore("elasticsearch", SearchElasticsearchPlugin.PluginId, SearchElasticsearchPlugin.ProviderKey, "docker.elastic.co/elasticsearch/elasticsearch:9.2.0", "ES_JAVA_OPTS", "/usr/share/elasticsearch/data"),
            "opensearch" => new EngineScaleStore("opensearch", SearchOpenSearchPlugin.PluginId, SearchOpenSearchPlugin.ProviderKey, "public.ecr.aws/opensearchproject/opensearch:3.3.0", "OPENSEARCH_JAVA_OPTS", "/usr/share/opensearch/data"),
            _ => throw new ArgumentException($"There is no scale store '{key}'.", nameof(key)),
        };

        try
        {
            var settings = await store.StartServerAsync(profile, cancellationToken).ConfigureAwait(false);
            foreach (var (name, value) in profile.StoreSettings)
            {
                settings[name] = value;
            }

            var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["PrismRag:Plugins:Load:Enabled:0"] = store.PluginId,
                ["PrismRag:Plugins:Load:Enabled:1"] = AnalysisStandardPlugin.PluginId,
                ["PrismRag:Plugins:SearchIndex:Provider"] = store.ProviderKey,
            };
            foreach (var (name, value) in settings)
            {
                configuration[$"PrismRag:Plugins:Catalogue:{store.PluginId}:{name}"] = value;
                store.Description["setting." + name] = name.Contains("Password", StringComparison.OrdinalIgnoreCase) || name.Contains("ConnectionString", StringComparison.Ordinal) ? "(set)" : value;
            }

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHttpClient("scale");
            services.AddPrismRagPlugins(
                new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(),
                new ScaleHostEnvironment(),
                PluginCatalog.FromAssemblies(store.PluginAssembly, typeof(AnalysisStandardPlugin).Assembly));
            store._services = services.BuildServiceProvider();
            store.Provider = store._services.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
            store.Description["memoryGiB"] = profile.StoreMemoryGiB.ToString(CultureInfo.InvariantCulture);
            store.SettleLimit = profile.SettleLimit;
            return store;
        }
        catch
        {
            await store.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// The store's infrastructure objects by kind: relations, indexes, policies and roles; collections and shards; indexes
    /// and shards. A shared collection keeps these the same however many workspaces write to it (NFR-SCALE-005).
    /// </summary>
    public abstract Task<IReadOnlyDictionary<string, long>> CountObjectsAsync(CancellationToken cancellationToken);

    /// <summary>Makes what was written searchable as a reader of the store would find it: refreshed, indexed, analysed.</summary>
    public abstract Task SettleAsync(CollectionName collection, CancellationToken cancellationToken);

    /// <summary>
    /// The records a read of the collection outside the store's port sees without a workspace: for the PostgreSQL store,
    /// the application role's count without the workspace setting, which row-level security answers with none. Null for a
    /// store whose only way in is the port, which cannot express a read without a scope.
    /// </summary>
    public virtual Task<long?> UnscopedReadAsync(CollectionName collection, CancellationToken cancellationToken) => Task.FromResult<long?>(null);

    /// <summary>The bytes of the store's data folder in its container; null for a server the run did not start.</summary>
    public async Task<long?> DiskBytesAsync(CancellationToken cancellationToken)
    {
        if (ContainerName is null)
        {
            return null;
        }

        var result = await DockerCli.RunAsync(["exec", ContainerName, "du", "-sb", DataFolder], cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0 && long.TryParse(result.Output.Split('\t', ' ')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) ? bytes : null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync().ConfigureAwait(false);
        }

        await StopServerAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>The plugin's id.</summary>
    protected abstract string PluginId { get; }

    /// <summary>The plugin's provider key.</summary>
    protected abstract string ProviderKey { get; }

    /// <summary>The plugin's assembly.</summary>
    protected abstract System.Reflection.Assembly PluginAssembly { get; }

    /// <summary>Starts or finds the server and returns the plugin's settings for it.</summary>
    protected abstract Task<Dictionary<string, string>> StartServerAsync(ScaleProfile profile, CancellationToken cancellationToken);

    /// <summary>Stops the server the run started.</summary>
    protected abstract ValueTask StopServerAsync();

    /// <summary>A name for a container of this run.</summary>
    protected static string NewContainerName(string store) => $"prismrag-scale-{store}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}";

    /// <summary>A container of the run: named, labelled, held to the profile's memory.</summary>
    protected static ContainerBuilder Container(string image, string name, ScaleProfile profile) => new ContainerBuilder(image)
        .WithName(name)
        .WithLabel("prismrag.test", "scale")
        .WithCreateParameterModifier(parameters =>
        {
            parameters.HostConfig ??= new Docker.DotNet.Models.HostConfig();
            parameters.HostConfig.Memory = profile.StoreMemoryGiB * 1024L * 1024 * 1024;
        });

    /// <summary>The JSON of a REST call.</summary>
    protected static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
    }

    private sealed class ScaleHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Scale";

        public string ApplicationName { get; set; } = "PrismRag.LoadTests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>
/// The PostgreSQL search store: a database prepared as the migrator prepares the platform's (the application role, then the
/// plugin's scripts run by the owner), on PostgreSQL with <c>pgvector</c> sized for the run (a quarter of the memory as
/// shared buffers, a gigabyte of shared memory for parallel scans, a gigabyte for building indexes).
/// </summary>
internal sealed class PostgresScaleStore : ScaleStore
{
    private ScalePostgres? _server;
    private string _owner = string.Empty;

    public override string Key => "postgres";

    protected override string PluginId => SearchPostgresPlugin.PluginId;

    protected override string ProviderKey => SearchPostgresPlugin.ProviderKey;

    protected override System.Reflection.Assembly PluginAssembly => typeof(SearchPostgresPlugin).Assembly;

    protected override string DataFolder => "/var/lib/postgresql/data";

    protected override async Task<Dictionary<string, string>> StartServerAsync(ScaleProfile profile, CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable("PRISMRAG_SCALE_POSTGRES") is { Length: > 0 } external)
        {
            _owner = external;
            Description["server"] = "PRISMRAG_SCALE_POSTGRES";
            return new Dictionary<string, string>(StringComparer.Ordinal) { ["ConnectionString"] = external };
        }

        ContainerName = NewContainerName(Key);
        _server = new ScalePostgres(ContainerName, profile.StoreMemoryGiB);
        await _server.InitializeAsync().ConfigureAwait(false);
        _owner = await _server.CreateDatabaseAsync("prismrag_scale", cancellationToken).ConfigureAwait(false);
        await using (var connection = new NpgsqlConnection(_owner))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, """
                DO $role$
                BEGIN
                    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'prismrag_app') THEN
                        CREATE ROLE prismrag_app NOLOGIN;
                    END IF;
                END
                $role$;
                GRANT USAGE ON SCHEMA public TO prismrag_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO prismrag_app;
                """, cancellationToken).ConfigureAwait(false);
            foreach (var script in SearchPostgresSchema.Schema.Scripts)
            {
                await ExecuteAsync(connection, script.Sql, cancellationToken).ConfigureAwait(false);
            }
        }

        Description["server"] = PostgresFixture.DefaultImage;
        Description["sharedBuffersMiB"] = ScalePostgres.SharedBuffersMiB(profile.StoreMemoryGiB).ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string>(StringComparer.Ordinal) { ["ConnectionString"] = _owner };
    }

    public override Task<IReadOnlyDictionary<string, long>> CountObjectsAsync(CancellationToken cancellationToken) => PostgresObjects.CountAsync(_owner, cancellationToken);

    public override async Task SettleAsync(CollectionName collection, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, $"VACUUM ANALYZE \"{collection.Value}\"", cancellationToken, TimeSpan.FromHours(2)).ConfigureAwait(false);
    }

    public override async Task<long?> UnscopedReadAsync(CollectionName collection, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var role = new NpgsqlCommand($"SET LOCAL ROLE {PostgresSearchOptions.DefaultApplicationRole}", connection, transaction))
        {
            await role.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM \"{collection.Value}\"", connection, transaction);
        try
        {
            return Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        catch (PostgresException)
        {
            // Refused outright: nothing read.
            return 0;
        }
    }

    protected override async ValueTask StopServerAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = (int)(timeout ?? TimeSpan.FromMinutes(5)).TotalSeconds };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class ScalePostgres(string name, int memoryGiB) : PostgresFixture(DefaultImage, builder => Configure(builder, name, memoryGiB))
    {
        public static int SharedBuffersMiB(int memoryGiB) => memoryGiB * 1024 / 4;

        private static PostgreSqlBuilder Configure(PostgreSqlBuilder builder, string name, int memoryGiB) => builder
            .WithName(name)
            .WithLabel("prismrag.test", "scale")
            .WithCommand(
                "-c", string.Create(CultureInfo.InvariantCulture, $"shared_buffers={SharedBuffersMiB(memoryGiB)}MB"),
                "-c", string.Create(CultureInfo.InvariantCulture, $"effective_cache_size={memoryGiB * 1024 * 3 / 4}MB"),
                "-c", "maintenance_work_mem=1GB",
                "-c", "work_mem=32MB",
                "-c", "max_parallel_workers_per_gather=4",
                "-c", "max_wal_size=2GB",
                "-c", "checkpoint_timeout=15min",
                "-c", "synchronous_commit=off",
                "-c", "log_min_duration_statement=1000")
            .WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig ??= new Docker.DotNet.Models.HostConfig();
                parameters.HostConfig.Memory = memoryGiB * 1024L * 1024 * 1024;
                parameters.HostConfig.ShmSize = 1L * 1024 * 1024 * 1024;
            });
    }
}

/// <summary>
/// The Qdrant store, on the image the deployment pins: one collection a vector width, the workspace its payload's tenant key
/// with a graph of its own (the plugin's default <c>HnswM=0</c>, <c>PayloadM=16</c>).
/// </summary>
internal sealed class QdrantScaleStore : ScaleStore
{
    private IContainer? _container;
    private Uri _rest = null!;

    public override string Key => "qdrant";

    protected override string PluginId => SearchQdrantPlugin.PluginId;

    protected override string ProviderKey => SearchQdrantPlugin.ProviderKey;

    protected override System.Reflection.Assembly PluginAssembly => typeof(SearchQdrantPlugin).Assembly;

    protected override string DataFolder => "/qdrant/storage";

    protected override async Task<Dictionary<string, string>> StartServerAsync(ScaleProfile profile, CancellationToken cancellationToken)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["Timeout"] = "00:10:00" };
        if (Environment.GetEnvironmentVariable("PRISMRAG_SCALE_QDRANT") is { Length: > 0 } external)
        {
            _rest = new Uri(Environment.GetEnvironmentVariable("PRISMRAG_SCALE_QDRANT_HTTP") ?? throw new InvalidOperationException("A Qdrant server of a dedicated environment needs PRISMRAG_SCALE_QDRANT_HTTP, its REST address, as well."));
            Description["server"] = "PRISMRAG_SCALE_QDRANT";
            settings["Endpoint"] = external;
            return settings;
        }

        ContainerName = NewContainerName(Key);
        _container = Container(QdrantFixture.DefaultImage, ContainerName, profile)
            .WithPortBinding(6334, assignRandomHostPort: true)
            .WithPortBinding(6333, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(6333).ForPath("/readyz")))
            .Build();
        await _container.StartAsync(cancellationToken).ConfigureAwait(false);
        _rest = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(6333)}/");
        Description["server"] = QdrantFixture.DefaultImage;
        settings["Endpoint"] = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(6334)}";
        return settings;
    }

    public override async Task<IReadOnlyDictionary<string, long>> CountObjectsAsync(CancellationToken cancellationToken)
    {
        using var client = Http(_rest);
        var collections = (await GetJsonAsync(client, "collections", cancellationToken).ConfigureAwait(false)).GetProperty("result").GetProperty("collections").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToList();
        long shards = 0, payloadIndexes = 0;
        foreach (var collection in collections)
        {
            var cluster = (await GetJsonAsync(client, $"collections/{collection}/cluster", cancellationToken).ConfigureAwait(false)).GetProperty("result");
            shards += cluster.GetProperty("shard_count").GetInt64();
            var info = (await GetJsonAsync(client, $"collections/{collection}", cancellationToken).ConfigureAwait(false)).GetProperty("result");
            payloadIndexes += info.TryGetProperty("payload_schema", out var schema) ? schema.EnumerateObject().Count() : 0;
        }

        return new SortedDictionary<string, long>(StringComparer.Ordinal) { ["collections"] = collections.Count, ["shards"] = shards, ["payloadIndexes"] = payloadIndexes };
    }

    /// <summary>
    /// Waits until the collection's optimiser has indexed what was written (its status green), or for the settle limit,
    /// after which the run searches it while the optimiser works and the report says so.
    /// </summary>
    public override async Task SettleAsync(CollectionName collection, CancellationToken cancellationToken)
    {
        using var client = Http(_rest);
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            var info = (await GetJsonAsync(client, $"collections/{collection.Value}", cancellationToken).ConfigureAwait(false)).GetProperty("result");
            var status = info.GetProperty("status").GetString() ?? "unknown";
            Description["segments"] = info.GetProperty("segments_count").GetInt64().ToString(CultureInfo.InvariantCulture);
            Description["statusWhenSearched"] = status;
            Description["indexedVectorsWhenSearched"] = info.TryGetProperty("indexed_vectors_count", out var indexed) ? indexed.GetInt64().ToString(CultureInfo.InvariantCulture) : "unknown";
            if (status == "green" || TimeProvider.System.GetElapsedTime(started) > SettleLimit)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async ValueTask StopServerAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Elasticsearch or OpenSearch: one index a collection under the run's prefix, shared by every workspace and routed by it.
/// The run writes without waiting for each write to be searchable (<c>RefreshOnWrite=false</c>) and refreshes once the
/// corpus is written, as a bulk load should; the images are their vendors' own, pulled for the run and never redistributed.
/// </summary>
internal sealed class EngineScaleStore(string key, string pluginId, string providerKey, string image, string javaOptions, string dataFolder) : ScaleStore
{
    private IContainer? _container;
    private Uri _rest = null!;
    private const string Prefix = "prismrag_scale_";

    public override string Key => key;

    protected override string PluginId => pluginId;

    protected override string ProviderKey => providerKey;

    protected override System.Reflection.Assembly PluginAssembly => key == "elasticsearch" ? typeof(SearchElasticsearchPlugin).Assembly : typeof(SearchOpenSearchPlugin).Assembly;

    protected override string DataFolder => dataFolder;

    protected override async Task<Dictionary<string, string>> StartServerAsync(ScaleProfile profile, CancellationToken cancellationToken)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["IndexPrefix"] = Prefix,
            ["Replicas"] = "0",
            ["RefreshOnWrite"] = "false",
            ["Timeout"] = "00:10:00",
        };
        if (Environment.GetEnvironmentVariable("PRISMRAG_SCALE_" + key.ToUpperInvariant()) is { Length: > 0 } external)
        {
            _rest = new Uri(external.TrimEnd('/') + "/");
            Description["server"] = "PRISMRAG_SCALE_" + key.ToUpperInvariant();
            settings.Remove("Replicas");
            settings["Endpoint"] = external;
            return settings;
        }

        ContainerName = NewContainerName(key);
        var heap = Math.Max(1, profile.StoreMemoryGiB / 2);
        var builder = Container(image, ContainerName, profile)
            .WithEnvironment("discovery.type", "single-node")
            .WithEnvironment("cluster.routing.allocation.disk.threshold_enabled", "false")
            .WithEnvironment(javaOptions, string.Create(CultureInfo.InvariantCulture, $"-Xms{heap}g -Xmx{heap}g"))
            .WithPortBinding(9200, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(9200).ForPath("/_cluster/health?wait_for_status=yellow&timeout=60s")));
        builder = key == "elasticsearch"
            ? builder.WithEnvironment("xpack.security.enabled", "false").WithEnvironment("xpack.ml.enabled", "false")
            : builder.WithEnvironment("DISABLE_SECURITY_PLUGIN", "true").WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true");
        _container = builder.Build();
        await _container.StartAsync(cancellationToken).ConfigureAwait(false);
        _rest = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(9200)}/");
        Description["server"] = image;
        Description["heapGiB"] = heap.ToString(CultureInfo.InvariantCulture);
        settings["Endpoint"] = _rest.ToString();
        return settings;
    }

    public override async Task<IReadOnlyDictionary<string, long>> CountObjectsAsync(CancellationToken cancellationToken)
    {
        using var client = Http(_rest);
        var indexes = await GetJsonAsync(client, $"_cat/indices/{Prefix}*?format=json", cancellationToken).ConfigureAwait(false);
        var shards = await GetJsonAsync(client, $"_cat/shards/{Prefix}*?format=json", cancellationToken).ConfigureAwait(false);
        return new SortedDictionary<string, long>(StringComparer.Ordinal) { ["indexes"] = indexes.GetArrayLength(), ["shards"] = shards.GetArrayLength() };
    }

    /// <summary>Refreshes the collection's index, so that everything written is searchable.</summary>
    public override async Task SettleAsync(CollectionName collection, CancellationToken cancellationToken)
    {
        using var client = Http(_rest);
        using (var refresh = await client.PostAsync(new Uri($"{Prefix}{collection.Value}/_refresh", UriKind.Relative), null, cancellationToken).ConfigureAwait(false))
        {
            refresh.EnsureSuccessStatusCode();
        }

        var segments = await GetJsonAsync(client, $"_cat/segments/{Prefix}{collection.Value}?format=json", cancellationToken).ConfigureAwait(false);
        Description["segments"] = segments.GetArrayLength().ToString(CultureInfo.InvariantCulture);
    }

    protected override async ValueTask StopServerAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>The objects of a PostgreSQL database outside its catalogue: what a workspace must not add one of (NFR-SCALE-005).</summary>
public static class PostgresObjects
{
    /// <summary>
    /// The database's tables, indexes, other relations (sequences, views), policies, roles, schemas and functions; the
    /// temporary schemas PostgreSQL makes for a connection that uses temporary tables belong to the connection and are left out.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, long>> CountAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            WITH relations AS (
                SELECT c.relkind FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%')
            SELECT
              (SELECT count(*) FROM relations WHERE relkind IN ('r', 'p')),
              (SELECT count(*) FROM relations WHERE relkind IN ('i', 'I')),
              (SELECT count(*) FROM relations WHERE relkind NOT IN ('r', 'p', 'i', 'I')),
              (SELECT count(*) FROM pg_policy),
              (SELECT count(*) FROM pg_roles),
              (SELECT count(*) FROM pg_namespace WHERE nspname NOT LIKE 'pg\_temp\_%' AND nspname NOT LIKE 'pg\_toast\_temp\_%'),
              (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname NOT IN ('pg_catalog', 'information_schema'))
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new SortedDictionary<string, long>(StringComparer.Ordinal)
        {
            ["tables"] = reader.GetInt64(0),
            ["indexes"] = reader.GetInt64(1),
            ["otherRelations"] = reader.GetInt64(2),
            ["policies"] = reader.GetInt64(3),
            ["roles"] = reader.GetInt64(4),
            ["schemas"] = reader.GetInt64(5),
            ["functions"] = reader.GetInt64(6),
        };
    }
}
