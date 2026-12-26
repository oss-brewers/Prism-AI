using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Agents.AI.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

/// <summary>One PostgreSQL container for the tests of this assembly that need no API host, and a migrated database for each.</summary>
internal static class IngestionServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static Task<PostgresFixture> ServerAsync() => _server.Value;

    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var module in new Func<string, DbContext>[] { ModuleContexts.AiRuntime, ModuleContexts.Ingestion })
        {
            await using var context = module(database);
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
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

/// <summary>The documents of a test, standing for the Knowledge module: every dataset is readable, and the states set are recorded.</summary>
internal sealed class FakeDocuments : IDocumentLifecycle
{
    private readonly ConcurrentDictionary<DocumentId, IngestibleDocument> _documents = new();

    public ConcurrentQueue<(DocumentId Document, DocumentIngestionStatus Status)> Changes { get; } = new();

    public IngestibleDocument Add(DatasetId dataset, string template, int activeGeneration = 0)
    {
        var document = new IngestibleDocument(DocumentId.New(), dataset, "report.txt", "text/plain", 10, new string('a', 64), "pending", activeGeneration, Modes.General() with { Template = template }, "embed@main@scripted", $"ws/{WorkspaceId.New()}/cas/aa/report");
        _documents[document.Id] = document;
        return document;
    }

    public IngestibleDocument Add(IngestibleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _documents[document.Id] = document;
        return document;
    }

    public void Remove(DocumentId document) => _documents.TryRemove(document, out _);

    public ConcurrentDictionary<DocumentId, string> Thumbnails { get; } = new();

    public Task<bool> SetThumbnailAsync(DocumentId document, string blobKey, CancellationToken cancellationToken)
    {
        if (!_documents.ContainsKey(document))
        {
            return Task.FromResult(false);
        }

        Thumbnails[document] = blobKey;
        return Task.FromResult(true);
    }

    public DocumentIngestionStatus? StatusOf(DocumentId document) => Changes.Where(change => change.Document == document).Select(change => (DocumentIngestionStatus?)change.Status).LastOrDefault();

    public Task<IReadOnlyList<IngestibleDocument>> FindAsync(DatasetId dataset, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IngestibleDocument>>([.. documents.Where(_documents.ContainsKey).Select(id => Current(_documents[id])).Where(document => document.Dataset == dataset)]);

    public Task<IngestibleDocument?> FindAsync(DocumentId document, CancellationToken cancellationToken) => Task.FromResult(_documents.GetValueOrDefault(document) is { } found ? Current(found) : null);

    // A document with the generation the indexer activated, if it activated one.
    private IngestibleDocument Current(IngestibleDocument document) => Active.TryGetValue(document.Id, out var active) ? document with { ActiveGeneration = active } : document;

    /// <summary>Runs as each state is set, after it is recorded: a test's stand-in for what happens meanwhile.</summary>
    public Func<DocumentId, DocumentIngestionStatus, Task>? OnStatus { get; set; }

    public async Task<bool> SetIngestionStatusAsync(DocumentId document, DocumentIngestionStatus status, CancellationToken cancellationToken)
    {
        Changes.Enqueue((document, status));
        if (OnStatus is { } meanwhile)
        {
            await meanwhile(document, status).ConfigureAwait(false);
        }

        return _documents.ContainsKey(document);
    }

    public Task<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DatasetId>>([.. datasets]);

    public ConcurrentQueue<(DocumentId Document, int Generation)> Generations { get; } = new();

    /// <summary>Adds a document whose content is in the blob store, for the real stages.</summary>
    public IngestibleDocument Add(DatasetId dataset, string template, string name, string mediaType, string sha256, long size, string storageKey)
    {
        var document = new IngestibleDocument(DocumentId.New(), dataset, name, mediaType, size, sha256, "pending", 0, Modes.General() with { Template = template }, "embed@main@scripted", storageKey);
        _documents[document.Id] = document;
        return document;
    }

    public Task<bool> BeginGenerationAsync(DocumentId document, int generation, string configHash, CancellationToken cancellationToken)
    {
        Generations.Enqueue((document, generation));
        return Task.FromResult(_documents.ContainsKey(document));
    }

    /// <summary>The width of the vectors of every document's dataset.</summary>
    public int EmbeddingDimensions { get; set; } = 16;

    /// <summary>The workspace of documents read outside a workspace scope.</summary>
    public WorkspaceId Workspace { get; set; } = WorkspaceId.New();

    /// <summary>The active generation of each document, with the stage results of each generation activated.</summary>
    public ConcurrentDictionary<DocumentId, int> Active { get; } = new();

    public ConcurrentDictionary<(DocumentId Document, int Generation), IReadOnlyList<string>> StageResults { get; } = new();

    public ConcurrentQueue<(DocumentId Document, int Generation, DocumentStats Stats)> Activations { get; } = new();

    public ConcurrentQueue<(DocumentId Document, int Generation)> Abandoned { get; } = new();

    public ConcurrentQueue<DocumentId> Completed { get; } = new();

    public Task<DocumentIndexContext?> IndexContextAsync(DocumentId document, CancellationToken cancellationToken) =>
        Task.FromResult(_documents.GetValueOrDefault(document) is { } found
            ? new DocumentIndexContext(found.Id, PrismRag.Infrastructure.Tenancy.WorkspaceScope.CurrentWorkspace ?? Workspace, found.Dataset, found.Name, true, 0, "en", found.EmbeddingModel, EmbeddingDimensions, Active.GetValueOrDefault(document))
            : null);

    /// <summary>When set, no generation can be activated, as when its row was removed meanwhile.</summary>
    public bool RefusesActivation { get; set; }

    /// <summary>The manual changes to the chunks of each document.</summary>
    public ConcurrentDictionary<DocumentId, IReadOnlyList<ChunkOverrideDto>> Overrides { get; } = new();

    /// <summary>The settlements of manual changes: the generation and whether they were kept.</summary>
    public ConcurrentQueue<(DocumentId Document, int Generation, bool Keep)> Settled { get; } = new();

    /// <summary>The metadata of each document.</summary>
    public ConcurrentDictionary<DocumentId, IReadOnlyDictionary<string, System.Text.Json.JsonElement>> Metadata { get; } = new();

    public Task<IReadOnlyList<IndexedDocument>> IndexedAsync(DatasetId dataset, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IndexedDocument>>([.. _documents.Values
            .Where(document => document.Dataset == dataset && Active.ContainsKey(document.Id))
            .Select(document => new IndexedDocument(document.Id, Active[document.Id], StageResults.GetValueOrDefault((document.Id, Active[document.Id])) ?? [], new DocumentStats(0, 0, 0)))]);

    public Task<bool> SwitchEmbeddingModelAsync(DatasetId dataset, string model, int dimensions, IReadOnlyList<GenerationSwitch> generations, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The documents of a test do not change their dataset's model.");

    public Task<IReadOnlyList<ChunkOverrideDto>> OverridesAsync(DocumentId document, CancellationToken cancellationToken) =>
        Task.FromResult(Overrides.GetValueOrDefault(document) ?? []);

    public Task SettleOverridesAsync(DocumentId document, int generation, bool keep, CancellationToken cancellationToken)
    {
        Settled.Enqueue((document, generation, keep));
        if (!keep)
        {
            Overrides.TryRemove(document, out _);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, System.Text.Json.JsonElement>?> MergeMetadataAsync(DocumentId document, IReadOnlyDictionary<string, System.Text.Json.JsonElement> generated, CancellationToken cancellationToken)
    {
        if (!_documents.ContainsKey(document))
        {
            return Task.FromResult<IReadOnlyDictionary<string, System.Text.Json.JsonElement>?>(null);
        }

        var merged = new Dictionary<string, System.Text.Json.JsonElement>(Metadata.GetValueOrDefault(document) ?? new Dictionary<string, System.Text.Json.JsonElement>(), StringComparer.Ordinal);
        foreach (var (key, value) in generated)
        {
            merged[key] = value;
        }

        Metadata[document] = merged;
        return Task.FromResult<IReadOnlyDictionary<string, System.Text.Json.JsonElement>?>(merged);
    }

    public Task<bool> ActivateGenerationAsync(DocumentId document, int generation, DocumentStats stats, IReadOnlyList<string> stageResults, CancellationToken cancellationToken)
    {
        if (RefusesActivation || !_documents.ContainsKey(document))
        {
            return Task.FromResult(false);
        }

        Activations.Enqueue((document, generation, stats));
        Active[document] = generation;
        StageResults[(document, generation)] = stageResults;
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> CompleteGenerationAsync(DocumentId document, CancellationToken cancellationToken)
    {
        Completed.Enqueue(document);
        var active = Active.GetValueOrDefault(document);
        var kept = StageResults.GetValueOrDefault((document, active)) ?? [];
        var released = StageResults.Where(entry => entry.Key.Document == document && entry.Key.Generation != active).SelectMany(entry => entry.Value).Where(result => !kept.Contains(result)).Distinct().ToList();
        foreach (var key in StageResults.Keys.Where(key => key.Document == document && key.Generation != active).ToList())
        {
            StageResults.TryRemove(key, out _);
        }

        return Task.FromResult<IReadOnlyList<string>>(released);
    }

    public Task AbandonGenerationAsync(DocumentId document, int generation, CancellationToken cancellationToken)
    {
        Abandoned.Enqueue((document, generation));
        return Task.CompletedTask;
    }

    /// <summary>The rows written, by document and generation.</summary>
    public ConcurrentDictionary<(DocumentId Document, int Generation), IReadOnlyList<DatasetRow>> Rows { get; } = new();

    public Task<bool> WriteRowsAsync(DocumentId document, int generation, IReadOnlyList<DatasetRow> rows, CancellationToken cancellationToken)
    {
        Rows[(document, generation)] = rows;
        return Task.FromResult(true);
    }
}

/// <summary>What the stub stage nodes did, and the gates that hold them.</summary>
internal sealed class StageLog
{
    private readonly ConcurrentDictionary<string, (TaskCompletionSource Entered, TaskCompletionSource Released)> _gates = new(StringComparer.Ordinal);

    public ConcurrentQueue<string> Calls { get; } = new();

    public (TaskCompletionSource Entered, TaskCompletionSource Released) Gate(string tag) =>
        _gates.GetOrAdd(tag, _ => (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)));

    public Task EnteredAsync(string tag) => Gate(tag).Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    public void Release(string tag) => Gate(tag).Released.TrySetResult();

    public int Count(string node) => Calls.Count(call => call == node);
}

/// <summary>
/// A pipeline node that records that it ran, and does what its configuration says: <c>"fail": "transient"</c> or
/// <c>"permanent"</c> throws the port failure of that kind, <c>"gate"</c> waits until the test releases the tag.
/// </summary>
internal sealed class StageNodeFactory(string typeId, StageLog log) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = typeId == PipelineNodeTypes.Begin ? NodeCategory.Shared : NodeCategory.Ingestion,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new StageExecutor(context.ExecutorId, node, log);

    private sealed class StageExecutor(string executorId, NodeDefinition node, StageLog log) : NodeExecutor(executorId, node.Id)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            log.Calls.Enqueue(node.Id);
            if (node.Config.TryGetProperty("gate", out var gate))
            {
                var held = log.Gate(gate.GetString()!);
                held.Entered.TrySetResult();
                await held.Released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            if (node.Config.TryGetProperty("fail", out var fail))
            {
                throw fail.GetString() == "transient"
                    ? new TransientPortException("The parser service is not reachable for now.")
                    : new PermanentPortException("The file is damaged.");
            }

            return NodeResult.Default;
        }
    }
}

/// <summary>
/// The stage runner's stand-in for <see cref="StageNodeFactory"/> (C1.4): a stage that records that it ran and does what
/// its node's configuration says, so that the same test pipelines run on both engines.
/// </summary>
internal sealed class StubStage(string nodeType, StageLog log) : PrismRag.Ingestion.Stages.IIngestionStage
{
    public string NodeType => nodeType;

    public async ValueTask<PrismRag.Ingestion.Stages.StageOutcome> RunAsync(PrismRag.Ingestion.Stages.StageExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        log.Calls.Enqueue(execution.NodeId);
        if (execution.Config.ValueKind == System.Text.Json.JsonValueKind.Object && execution.Config.TryGetProperty("gate", out var gate))
        {
            var held = log.Gate(gate.GetString()!);
            held.Entered.TrySetResult();
            await held.Released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (execution.Config.ValueKind == System.Text.Json.JsonValueKind.Object && execution.Config.TryGetProperty("fail", out var fail))
        {
            throw fail.GetString() == "transient"
                ? new TransientPortException("The parser service is not reachable for now.")
                : new PermanentPortException("The file is damaged.");
        }

        return new PrismRag.Ingestion.Stages.StageOutcome(execution.Handoff ?? new Pipeline.StageHandoff
        {
            Document = DocumentId.New(),
            Generation = 1,
            ConfigHash = "stub",
            Source = "stub",
            FileName = "stub.txt",
            MediaType = "text/plain",
            SizeBytes = 0,
            ContentHash = "stub",
        });
    }
}

/// <summary>Test pipelines by template: <c>ok</c>, <c>transient</c>, <c>permanent</c>, and <c>gated-*</c>, whose parser waits at a gate of that name.</summary>
internal sealed class TestPipelines : IPipelineCatalog
{
    private static readonly string[] _types = [PipelineNodeTypes.Begin, PipelineNodeTypes.Parser, PipelineNodeTypes.TokenChunker, PipelineNodeTypes.Indexer];

    public static IEnumerable<IWorkflowNodeFactory> Factories(StageLog log) => [.. _types.Select(type => new StageNodeFactory(type, log))];

    public static IEnumerable<PrismRag.Ingestion.Stages.IIngestionStage> Stages(StageLog log) => [.. _types.Select(type => new StubStage(type, log))];

    public string RefFor(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return "test:" + configuration.Mode.Template;
    }

    public CanvasDocument? Resolve(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return ForTemplate(configuration.Mode.Template);
    }

    public static CanvasDocument? ForTemplate(string template)
    {
        var parser = template switch
        {
            "ok" => "{}",
            "transient" => """{"fail":"transient"}""",
            "permanent" => """{"fail":"permanent"}""",
            _ when template.StartsWith("gated-", StringComparison.Ordinal) => $$"""{"gate":"{{template}}"}""",
            _ => null,
        };
        return parser is null ? null : CanvasSerializer.Deserialize($$$"""
            {"schemaVersion":"1.0","kind":"pipeline",
             "nodes":[{"id":"begin","type":"begin"},{"id":"parse","type":"parser","config":{{{parser}}}},{"id":"chunk","type":"chunker.token"},{"id":"index","type":"indexer"}],
             "edges":[{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"},{"from":"chunk","to":"index"}]}
            """);
    }
}

/// <summary>
/// The Ingestion module in a container of its own, as a worker has it, on a migrated database: the run services with the
/// in-memory workflow host, the stub stage nodes, the test pipelines and the fake documents.
/// </summary>
internal sealed class IngestionHarness : IAsyncDisposable
{
    private IngestionHarness(string database, ServiceProvider provider, FakeDocuments documents, StageLog log)
    {
        Database = database;
        Provider = provider;
        Documents = documents;
        Log = log;
    }

    public string Database { get; }

    public ServiceProvider Provider { get; }

    public FakeDocuments Documents { get; }

    public StageLog Log { get; }

    /// <summary>The embedding model of every dataset.</summary>
    public FakeModels Models { get; private init; } = new();

    public WorkspaceId Workspace { get; } = WorkspaceId.New();

    public DatasetId Dataset { get; } = DatasetId.New();

    public static async Task<IngestionHarness> CreateAsync(IReadOnlyDictionary<string, string?>? settings = null, bool realStages = false, Action<IServiceCollection>? configure = null)
    {
        var database = await IngestionServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        var values = new Dictionary<string, string?>(InMemoryPlugin.Settings, StringComparer.Ordinal)
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Ingestion:Cancellation:CheckInterval"] = "00:00:00.200",
            ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var documents = new FakeDocuments();
        var log = new StageLog();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHostRoles(configuration, HostKind.Worker);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddSingleton<IDocumentLifecycle>(documents);
        var models = new FakeModels(documents.EmbeddingDimensions);
        services.AddSingleton<PrismRag.Models.Contracts.IPlatformModelResolver>(models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(models);
        services.AddSingleton<PrismRag.Abstractions.Models.IDocumentModels>(models);
        if (!realStages)
        {
            services.AddSingleton<IPipelineCatalog, TestPipelines>();
        }

        services.AddSingleton<PrismRag.Abstractions.Operations.ISettings, DefaultSettings>();
        services.AddPrismRagJobs(configuration);
        services.AddIngestionModule(configuration);
        if (!realStages)
        {
            // The stub stages stand in for the module's own.
            services.RemoveAll<IWorkflowNodeFactory>();
            foreach (var factory in TestPipelines.Factories(log))
            {
                services.AddSingleton(factory);
            }

            services.RemoveAll<PrismRag.Ingestion.Stages.IIngestionStage>();
            foreach (var stage in TestPipelines.Stages(log))
            {
                services.AddSingleton(stage);
            }
        }

        configure?.Invoke(services);
        services.AddPrismRagPlugins(configuration, new TestEnvironment(), PluginCatalog.FromAssemblies(typeof(InMemoryPlugin).Assembly));
        return new IngestionHarness(database, services.BuildServiceProvider(), documents, log) { Models = models };
    }

    /// <summary>Runs work in the harness's workspace, in a scope of its own.</summary>
    public async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(Workspace))
        {
            await using var scope = Provider.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }
    }

    /// <summary>Starts runs of documents of the given templates, and answers their ids.</summary>
    public async Task<IReadOnlyList<Guid>> StartAsync(params string[] templates)
    {
        var added = templates.Select(template => Documents.Add(Dataset, template)).ToList();
        var started = await InAsync(services => services.GetRequiredService<Contracts.IIngestionService>().StartAsync(Dataset, new Contracts.IngestionDocumentsRequest([.. added.Select(document => document.Id)]), Contracts.IngestionTriggers.Manual, TestContext.Current.CancellationToken));
        started.IsSuccess.Should().BeTrue(started.IsFailure ? started.Error.Message : null);
        return [.. started.Value.Select(run => run.Id)];
    }

    /// <summary>Runs the job of a run as the worker would, on the attempt given.</summary>
    public Task<JobOutcome> HandleAsync(Guid run, int attempt = 1, int maximumAttempts = 3) =>
        HandleAsync(run, TestContext.Current.CancellationToken, attempt, maximumAttempts);

    /// <summary>Runs the job of a run as the worker would, until the token given is cancelled, as when the host stops.</summary>
    public Task<JobOutcome> HandleAsync(Guid run, CancellationToken stopping, int attempt = 1, int maximumAttempts = 3) =>
        InAsync(services => services.GetRequiredService<IngestionJobHandler>().HandleAsync(
            new IngestionJob(Workspace, run),
            new JobContext(IngestionJob.Envelope(Workspace, run, IdFactory.System), attempt, maximumAttempts),
            stopping));

    public Task<IngestionRun> RunAsync(Guid run) =>
        InAsync(services => services.GetRequiredService<Infrastructure.IngestionDbContext>().Runs.AsNoTracking().Include(candidate => candidate.Stages).SingleAsync(candidate => candidate.Id == run, TestContext.Current.CancellationToken));

    public Task<List<string>> MessagesAsync(Guid run) =>
        InAsync(services => services.GetRequiredService<Infrastructure.IngestionDbContext>().Messages.AsNoTracking().Where(message => message.RunId == run).OrderBy(message => message.Sequence).Select(message => message.Text).ToListAsync(TestContext.Current.CancellationToken));

    public Task<long> OutboxAsync(string type) =>
        IngestionServer.CountAsync(Database, $"SELECT count(*) FROM {PrismRag.Infrastructure.Messaging.PlatformTables.OutboxTable} WHERE type = @type", ("type", type));

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "PrismRag.Ingestion.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    // The settings' defaults, standing for the Platform module.
    private sealed class DefaultSettings : PrismRag.Abstractions.Operations.ISettings
    {
        public Task<T> GetAsync<T>(PrismRag.Abstractions.Operations.SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) => Task.FromResult(key.Default);

        public Task<SharedKernel.Result> SetAsync<T>(PrismRag.Abstractions.Operations.SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
