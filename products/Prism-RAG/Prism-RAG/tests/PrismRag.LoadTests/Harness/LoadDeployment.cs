using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Npgsql;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Plugins.Secrets.DataProtection;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using Testcontainers.PostgreSql;

namespace PrismRag.LoadTests.Harness;

/// <summary>
/// The administrator the harness acts as (C3.4): Prism-RAG keeps no accounts, so the deployment's identity provider gives
/// the administrator's access token for each tenant, and names the tenant of each workspace of the corpus.
/// </summary>
/// <param name="Token">The administrator's access token in a tenant; in their own when none is named.</param>
/// <param name="Tenant">The tenant of a workspace of the corpus, by its name.</param>
public sealed record LoadAdministrator(Func<string?, string> Token, Func<string, string> Tenant);

/// <summary>The roles a load run scales.</summary>
public enum ScaledRole
{
    /// <summary>The API hosts.</summary>
    Api,

    /// <summary>The ingestion workers.</summary>
    Worker,
}

/// <summary>
/// What a load run drives: the API hosts' addresses, the simulated model the deployment reaches, the administrator, the
/// hosts' probes, and replicas added or removed. <see cref="LoadDeployments.StartAsync"/> starts the one the environment
/// names.
/// </summary>
public interface ILoadDeployment : IAsyncDisposable
{
    /// <summary>The addresses of the API, one a replica where the run balances itself, or one behind a balancer.</summary>
    IReadOnlyList<Uri> ApiAddresses { get; }

    /// <summary>The simulated model, on this machine.</summary>
    SimulatedModelEndpoint Model { get; }

    /// <summary>The model's base address as the deployment reaches it.</summary>
    Uri ModelAddressForDeployment { get; }

    /// <summary>The administrator.</summary>
    LoadAdministrator Administrator { get; }

    /// <summary>The probes of the hosts' memory and handles.</summary>
    IReadOnlyList<IResourceProbe> Probes { get; }

    /// <summary>Whether replicas can be added and removed.</summary>
    bool CanScale { get; }

    /// <summary>Sets the replicas of a role and waits until they serve.</summary>
    Task ScaleAsync(ScaledRole role, int replicas, CancellationToken cancellationToken);
}

/// <summary>Starts the deployment a run drives.</summary>
public static class LoadDeployments
{
    /// <summary>The variable naming a deployment to drive: its API's base address. Unset, the run starts its own.</summary>
    public const string TargetVariable = "PRISM_RAG_LOAD_TARGET";

    /// <summary>
    /// The deployment <see cref="TargetVariable"/> names, or the API host started in this process with PostgreSQL in a
    /// container of this run.
    /// </summary>
    public static async Task<ILoadDeployment> StartAsync(LoadProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var options = new SimulatedModelOptions
        {
            FirstToken = profile.ModelFirstToken,
            TokenInterval = profile.ModelTokenInterval,
            Tokens = profile.ModelTokens,
            Dimensions = profile.Corpus.Dimensions,
            EmbeddingLatency = profile.ModelEmbeddingLatency,
            Port = int.TryParse(Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_MODEL_PORT"), CultureInfo.InvariantCulture, out var port) ? port : 0,
        };
        return Environment.GetEnvironmentVariable(TargetVariable) is { Length: > 0 } target
            ? await RemoteDeployment.StartAsync(new Uri(target.TrimEnd('/') + "/"), options, cancellationToken).ConfigureAwait(false)
            : await InProcessDeployment.StartAsync(options, LoadReport.Folder(profile), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The API host in this process, on ports of this machine, as replicas of one deployment: PostgreSQL with
/// <c>pgvector</c> in a container of this run (named <c>prismrag-load-…</c>, with a memory limit), the PostgreSQL search
/// store, job queue, events and leases, the Data Protection secret store, and files in a folder the replicas share. API
/// replicas serve the API only; worker replicas run ingestion. The smoke profile's deployment.
/// </summary>
public sealed class InProcessDeployment : ILoadDeployment
{
    private const string Email = "load@example.com";

    private readonly LoadPostgres _server;
    private readonly DirectoryInfo _files = Directory.CreateTempSubdirectory("prismrag-load-files-");
    private readonly string _secretKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly List<ApiTestHost> _api = [];
    private readonly List<ApiTestHost> _workers = [];
    private string _database = string.Empty;

    private readonly string _reports;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _tenants = new(StringComparer.Ordinal);
    private LoadAdministrator? _administrator;

    private InProcessDeployment(LoadPostgres server, SimulatedModelEndpoint model, string reports)
    {
        _server = server;
        Model = model;
        _reports = reports;
    }

    /// <inheritdoc />
    public IReadOnlyList<Uri> ApiAddresses => [.. _api.Select(host => host.Address)];

    /// <inheritdoc />
    public SimulatedModelEndpoint Model { get; }

    /// <inheritdoc />
    public Uri ModelAddressForDeployment => Model.BaseAddress;

    /// <inheritdoc />
    public LoadAdministrator Administrator => _administrator ??= Administer(_api[0].Identities);

    /// <inheritdoc />
    public IReadOnlyList<IResourceProbe> Probes { get; } = [new ThisProcessProbe()];

    /// <inheritdoc />
    public bool CanScale => true;

    /// <summary>The connection string of the deployment's database, as its owner: for a scale run's reads of the catalogue and the queue.</summary>
    public string Database => _database;

    /// <summary>
    /// Starts PostgreSQL, migrates a database, and starts one API replica and one worker. The statements PostgreSQL logs
    /// as slow are written to <c>postgres-slow.log</c> in the reports' folder when the deployment stops.
    /// </summary>
    public static async Task<InProcessDeployment> StartAsync(SimulatedModelOptions options, string reports, CancellationToken cancellationToken)
    {
        var server = new LoadPostgres();
        await server.InitializeAsync().ConfigureAwait(false);
        var model = await SimulatedModelEndpoint.StartAsync(options, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        var deployment = new InProcessDeployment(server, model, reports);

        // A first host migrates the database and installs the search store; the plugins' own tables are added after it.
        await using (var migrating = await ApiTestHost.StartAsync(server, new ApiTestHostOptions { PostgresSearch = true }, cancellationToken).ConfigureAwait(false))
        {
            deployment._database = migrating.Database;
        }

        await using (var connection = new NpgsqlConnection(deployment._database))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            foreach (var script in QueuePostgresSchema.Schema.Scripts.Concat(SecretsSchema.Schema.Scripts))
            {
                await using var command = new NpgsqlCommand(script.Sql, connection);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await deployment.ScaleAsync(ScaledRole.Api, 1, cancellationToken).ConfigureAwait(false);
        await deployment.ScaleAsync(ScaledRole.Worker, 1, cancellationToken).ConfigureAwait(false);
        return deployment;
    }

    /// <inheritdoc />
    public async Task ScaleAsync(ScaledRole role, int replicas, CancellationToken cancellationToken)
    {
        var hosts = role == ScaledRole.Api ? _api : _workers;
        while (hosts.Count < replicas)
        {
            hosts.Add(await StartHostAsync(role, hosts.Count, cancellationToken).ConfigureAwait(false));
        }

        while (hosts.Count > replicas)
        {
            var host = hosts[^1];
            hosts.RemoveAt(hosts.Count - 1);
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    // The administrator of the test identity provider, whose tokens every replica trusts, and a tenant per workspace name.
    private LoadAdministrator Administer(TestIdentities identities)
    {
        var administrator = identities.Register(Email, platformAdmin: true);
        return new LoadAdministrator(tenant => identities.Token(administrator, tenant), name => _tenants.GetOrAdd(name, _ => identities.CreateTenant(administrator)));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _api.Concat(_workers).Reverse().ToList())
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }

        await Model.DisposeAsync().ConfigureAwait(false);
        var log = await DockerCli.RunAsync(["logs", _server.Name], CancellationToken.None).ConfigureAwait(false);
        Directory.CreateDirectory(_reports);
        await File.WriteAllTextAsync(Path.Combine(_reports, "postgres-slow.log"), log.Output, CancellationToken.None).ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
        _files.Delete(recursive: true);
    }

    private Task<ApiTestHost> StartHostAsync(ScaledRole role, int index, CancellationToken cancellationToken)
    {
        string[] plugins = ["parsing.text", "parsing.web", "parsing.office", "parsing.pdf", "chunking.builtin", "analysis.standard", "strategies.builtin", "queue.postgres", "storage.filesystem", "secrets.dataprotection"];
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [HostRoleSetting] = role == ScaledRole.Worker ? "ingestion" : null,
            ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
            ["Prism:Rag:Plugins:JobQueue:Provider"] = "postgres",
            ["Prism:Rag:Plugins:JobQueue:Options:ConnectionString"] = _database,
            ["Prism:Rag:Plugins:JobQueue:Options:PollInterval"] = "00:00:00.500",
            ["Prism:Rag:Plugins:EventBus:Provider"] = "postgres",
            ["Prism:Rag:Plugins:EventBus:Options:ConnectionString"] = _database,
            ["Prism:Rag:Plugins:Leases:Provider"] = "postgres",
            ["Prism:Rag:Plugins:Leases:Options:ConnectionString"] = _database,
            ["Prism:Rag:Plugins:BlobStore:Provider"] = "filesystem",
            ["Prism:Rag:Plugins:Catalogue:storage.filesystem:Root"] = _files.FullName,
            ["Prism:Rag:Plugins:SecretStore:Provider"] = "dataprotection",
            ["Prism:Rag:Plugins:SecretStore:Options:ConnectionString"] = _database,
            ["Prism:Rag:Plugins:SecretStore:Options:KeyEncryption"] = "Key",
            ["Prism:Rag:Plugins:SecretStore:Options:Key"] = _secretKey,
            // The simulated model as the deployment's Prism Gateway connection and its default models (C2.3), the embedding
            // model's width in the gateway's catalogue (its listing does not give it), and its address on this machine
            // allowed by the outbound guard.
            [$"Prism:Gateway:Connections:{LoadSession.Connection}:Provider"] = "openai-compatible",
            [$"Prism:Gateway:Connections:{LoadSession.Connection}:Endpoint"] = Model.BaseAddress.ToString().TrimEnd('/'),
            [$"Prism:Gateway:Connections:{LoadSession.Connection}:AllowInsecureTransport"] = "true",
            ["Prism:Gateway:Defaults:Chat"] = $"{LoadSession.Connection}/{SimulatedModelEndpoint.ChatModel}",
            ["Prism:Gateway:Defaults:Embedding"] = $"{LoadSession.Connection}/{SimulatedModelEndpoint.EmbeddingModel}",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.ChatModel}:Kind"] = "Chat",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.ChatModel}:Capabilities:0"] = "Streaming",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.ChatModel}:Capabilities:1"] = "StructuredOutput",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.ChatModel}:Capabilities:2"] = "Tools",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.EmbeddingModel}:Kind"] = "Embedding",
            [$"Prism:Gateway:Catalogue:{LoadSession.Connection}/{SimulatedModelEndpoint.EmbeddingModel}:EmbeddingDimensions"] = Model.Dimensions.ToString(CultureInfo.InvariantCulture),
            ["Prism:Rag:Http:Outbound:AllowedHosts:0"] = Model.BaseAddress.Host,
            ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning",
        };
        for (var plugin = 0; plugin < plugins.Length; plugin++)
        {
            settings[string.Create(CultureInfo.InvariantCulture, $"Prism:Rag:Plugins:Load:Enabled:{plugin + 1}")] = plugins[plugin];
        }

        return ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                OnPort = true,
                Database = _database,
                PostgresSearch = true,
                Settings = settings,
                Plugins =
                [
                    typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Web.ParsingWebPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Office.ParsingOfficePlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Pdf.ParsingPdfPlugin).Assembly,
                    typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                    typeof(PrismRag.Plugins.Strategies.StrategiesPlugin).Assembly,
                    typeof(QueuePostgresPlugin).Assembly,
                    typeof(PrismRag.Plugins.Storage.FileSystem.StorageFileSystemPlugin).Assembly,
                    typeof(SecretsDataProtectionPlugin).Assembly,
                ],
            },
            cancellationToken);
    }

    private const string HostRoleSetting = "Prism:Rag:Host:Roles";

    /// <summary>
    /// PostgreSQL with <c>pgvector</c> for a load run: a container of this run's own, labelled and named
    /// <c>prismrag-load-…</c>, held to 6 GiB with a buffer cache sized to it (at 3 GiB, a hundred concurrent answers'
    /// retrievals had a backend killed for memory).
    /// </summary>
    private sealed class LoadPostgres(string name) : PostgresFixture(DefaultImage, builder => Configure(builder, name))
    {
        public LoadPostgres()
            : this($"prismrag-load-pg-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}")
        {
        }

        /// <summary>The container's name.</summary>
        public string Name { get; } = name;

        // Statements slower than a quarter of a second are logged, for a run to say where its time went; with
        // PRISM_RAG_LOAD_EXPLAIN set, with their plans.
        private static PostgreSqlBuilder Configure(PostgreSqlBuilder builder, string name) => builder
            .WithName(name)
            .WithLabel("prism.rag.test", "load")
            .WithCommand("-c", "shared_buffers=512MB", "-c", "work_mem=16MB", "-c", "log_min_duration_statement=250")
            .WithCommand(Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_EXPLAIN") is { Length: > 0 }
                ? ["-c", "shared_preload_libraries=auto_explain", "-c", "auto_explain.log_min_duration=250", "-c", "auto_explain.log_analyze=on", "-c", "auto_explain.log_buffers=on"]
                : [])
            .WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig ??= new Docker.DotNet.Models.HostConfig();
                parameters.HostConfig.Memory = 6L * 1024 * 1024 * 1024;

                // Parallel queries share memory through /dev/shm, 64 MB by default, which concurrent searches ran out of.
                parameters.HostConfig.ShmSize = 1L * 1024 * 1024 * 1024;
            });
    }
}

/// <summary>
/// A deployment the run does not start, such as the scale profile in a cluster: <see cref="LoadDeployments.TargetVariable"/>
/// is its API's address (behind its balancer), <c>PRISM_RAG_LOAD_MODEL_URL</c> how it reaches the simulated model on this
/// machine (its port fixed with <c>PRISM_RAG_LOAD_MODEL_PORT</c>; the deployment's Prism Gateway connection must name it as
/// its endpoint, with its chat and embedding models as the defaults, as <see cref="InProcessDeployment"/> sets them, since a
/// tenant does not make models through Prism-RAG), <c>PRISM_RAG_LOAD_ADMIN_TOKEN</c> an administrator's
/// access token from its identity provider, valid in the tenant <c>PRISM_RAG_LOAD_TENANT</c>, in which every workspace of
/// the corpus then is,
/// <c>PRISM_RAG_LOAD_CONTAINERS</c> the containers to probe (comma-separated), and <c>PRISM_RAG_LOAD_SCALE_COMMAND</c> the
/// command that sets the replicas of a role, with <c>{role}</c> (<c>api</c> or <c>worker</c>) and <c>{replicas}</c> in it.
/// </summary>
public sealed class RemoteDeployment : ILoadDeployment
{
    private readonly string? _scaleCommand;

    private RemoteDeployment(Uri address, SimulatedModelEndpoint model, Uri modelForDeployment, LoadAdministrator administrator, IReadOnlyList<IResourceProbe> probes, string? scaleCommand)
    {
        ApiAddresses = [address];
        Model = model;
        ModelAddressForDeployment = modelForDeployment;
        Administrator = administrator;
        Probes = probes;
        _scaleCommand = scaleCommand;
    }

    /// <inheritdoc />
    public IReadOnlyList<Uri> ApiAddresses { get; }

    /// <inheritdoc />
    public SimulatedModelEndpoint Model { get; }

    /// <inheritdoc />
    public Uri ModelAddressForDeployment { get; }

    /// <inheritdoc />
    public LoadAdministrator Administrator { get; }

    /// <inheritdoc />
    public IReadOnlyList<IResourceProbe> Probes { get; }

    /// <inheritdoc />
    public bool CanScale => _scaleCommand is not null;

    /// <summary>Starts the simulated model and reads the deployment's settings.</summary>
    public static async Task<RemoteDeployment> StartAsync(Uri address, SimulatedModelOptions options, CancellationToken cancellationToken)
    {
        var model = await SimulatedModelEndpoint.StartAsync(options, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        var advertised = Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_MODEL_URL") is { Length: > 0 } url ? new Uri(url.TrimEnd('/') + "/") : model.BaseAddress;
        // A remote deployment's identity provider issues the token outside the harness: one token, valid in one tenant.
        var token = Required("PRISM_RAG_LOAD_ADMIN_TOKEN");
        var tenant = Required("PRISM_RAG_LOAD_TENANT");
        var administrator = new LoadAdministrator(_ => token, _ => tenant);
        var probes = (Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_CONTAINERS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(container => (IResourceProbe)new ContainerProbe(container))
            .ToList();
        return new RemoteDeployment(address, model, advertised, administrator, probes, Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_SCALE_COMMAND") is { Length: > 0 } command ? command : null);
    }

    /// <inheritdoc />
    public async Task ScaleAsync(ScaledRole role, int replicas, CancellationToken cancellationToken)
    {
        var command = (_scaleCommand ?? throw new InvalidOperationException("PRISM_RAG_LOAD_SCALE_COMMAND is not set; the deployment cannot be scaled."))
            .Replace("{role}", role == ScaledRole.Api ? "api" : "worker", StringComparison.Ordinal)
            .Replace("{replicas}", replicas.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var shell = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? new ProcessStartInfo("pwsh", ["-NoProfile", "-Command", command]) : new ProcessStartInfo("sh", ["-c", command]);
        shell.RedirectStandardOutput = true;
        shell.RedirectStandardError = true;
        using var process = Process.Start(shell) ?? throw new InvalidOperationException("The scale command did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"The scale command failed ({process.ExitCode}): {await output.ConfigureAwait(false)}{await error.ConfigureAwait(false)}");
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Model.DisposeAsync();

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : throw new InvalidOperationException($"A run against a deployment needs {variable}.");
}
