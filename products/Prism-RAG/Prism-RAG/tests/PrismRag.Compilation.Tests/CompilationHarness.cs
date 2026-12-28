using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using NSubstitute;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Testing.Models;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Templates.Contracts;

namespace PrismRag.Compilation.Tests;

/// <summary>One PostgreSQL container for the tests of this assembly that need no API host, and a migrated database for each harness.</summary>
internal static class CompilationServer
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

        await using (var compilation = ModuleContexts.Compilation(database))
        {
            await compilation.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    /// <summary>A value of the database, read as its owner, past row-level security.</summary>
    public static async Task<long> CountAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>
/// The Compilation module on a database of its own, with a fake clock, the stub compilers, and the Knowledge and Models
/// modules stood in for: a dataset catalogue that knows the harness's datasets, the indexed documents and their chunks
/// the harness was given, and no chat model.
/// </summary>
internal sealed class CompilationHarness : IAsyncDisposable
{
    private readonly ConcurrentDictionary<DocumentId, IReadOnlyList<ChunkView>> _chunks = new();

    private readonly ConcurrentDictionary<DatasetId, TenantId> _datasets = new();

    private CompilationHarness(string database, FakeTimeProvider clock, StubDocumentCompiler document, StubDatasetCompiler dataset)
    {
        Database = database;
        Clock = clock;
        DocumentCompiler = document;
        DatasetCompiler = dataset;
    }

    public string Database { get; }

    public FakeTimeProvider Clock { get; }

    public StubDocumentCompiler DocumentCompiler { get; }

    public StubDatasetCompiler DatasetCompiler { get; }

    public ServiceProvider Provider { get; private set; } = null!;

    public TenantId Workspace { get; } = TenantId.New();

    public DatasetId Dataset { get; } = DatasetId.New();

    public string Owner { get; } = TestSubjects.New();

    /// <summary>The chat model the compilations are handed; none unless a test sets one.</summary>
    public ChatModels Models { get; } = new();

    public static async Task<CompilationHarness> CreateAsync(bool withDatasetCompiler = true)
    {
        var database = await CompilationServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var harness = new CompilationHarness(database, clock, new StubDocumentCompiler(), new StubDatasetCompiler());
        harness._datasets[harness.Dataset] = harness.Workspace;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:prismrag"] = database }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddSingleton<IKnowledgeCompiler>(harness.DocumentCompiler);
        if (withDatasetCompiler)
        {
            services.AddSingleton<IKnowledgeCompiler>(harness.DatasetCompiler);
        }

        services.AddSingleton(harness.Catalog());
        services.AddSingleton(harness.Documents());
        services.AddSingleton(harness.ChunkStore());
        services.AddSingleton<IScriptedModelResolver>(harness.Models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IScriptedModelResolver>());
        services.AddSingleton(Substitute.For<PrismRag.Abstractions.Hosting.IKnowledgeAuthorizer>());
        services.AddSingleton<ITemplateResolver>(harness.Templates);
        services.AddCompilationModule(configuration);
        harness.Provider = services.BuildServiceProvider();
        return harness;
    }

    /// <summary>Another dataset, of another workspace unless one is given, which the catalogue knows.</summary>
    public (TenantId Workspace, DatasetId Dataset) OtherDataset(TenantId? of = null)
    {
        var workspace = of ?? TenantId.New();
        var dataset = DatasetId.New();
        _datasets[dataset] = workspace;
        return (workspace, dataset);
    }

    /// <summary>An indexed document of the harness's dataset with chunks of the texts given, under one heading.</summary>
    public DocumentId IndexedDocument(string heading, params string[] texts)
    {
        var document = DocumentId.New();
        _chunks[document] = [.. texts.Select((text, ordinal) => new ChunkView(Chunk.ComputeId(document, ChunkKind.Text, ordinal, text), ordinal, "text", text, text.Split(' ').Length, [1], [heading], true))];
        return document;
    }

    /// <summary>The chunks of a document as the pipeline hands them to the Compiler stage.</summary>
    public static IReadOnlyList<Chunk> ChunksOf(DocumentId document, string heading, params string[] texts) =>
        [.. texts.Select((text, ordinal) => new Chunk
        {
            Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text),
            Kind = ChunkKind.Text,
            Ordinal = ordinal,
            Text = text,
            HeadingPath = [heading],
            TokenCount = text.Split(' ').Length,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
        })];

    /// <summary>Runs work in a workspace (the harness's unless another is given), in a scope of its own.</summary>
    public async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work, TenantId? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(workspace ?? Workspace))
        {
            await using var scope = Provider.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }
    }

    public Task InAsync(Func<IServiceProvider, Task> work, TenantId? workspace = null) =>
        InAsync(async services =>
        {
            await work(services);
            return true;
        }, workspace);

    /// <summary>A template group of the workspace with a template of each kind given, and answers its id.</summary>
    /// <summary>The compilation templates the harness publishes, by version.</summary>
    public CompilationTemplateStore Templates { get; } = new();

    /// <summary>
    /// Publishes a compilation template with a compiler of each kind, each told to be brief, and the scripted chat model;
    /// its version's id, which the backlog and the runs record (C7.1).
    /// </summary>
    public Task<Guid> GroupAsync(TenantId? workspace = null, params string[] kinds) =>
        InAsync(services =>
        {
            var registry = services.GetRequiredService<CompilerRegistry>();
            var compilers = kinds.Select(kind => new { compiler = registry.Find(kind)?.Descriptor.Id ?? "compilation." + kind, globalRules = "Be brief." });
            return Task.FromResult(Templates.Publish(new { template = "prism.rag/1.0", kind = "compilation", model = "chat@main@scripted", compilers }));
        }, workspace);

    /// <summary>The pinned reference of a template the harness published.</summary>
    public string ReferenceOf(Guid version) => Templates.ReferenceOf(version);

    /// <summary>Queues a change as a document's ingestion or deletion would.</summary>
    public Task EnqueueAsync(Guid group, DocumentId? document, string kind = ArtifactKinds.Wiki, string reason = BacklogReasons.Changed, TenantId? workspace = null, DatasetId? dataset = null) =>
        InAsync(services => services.GetRequiredService<BacklogStore>().EnqueueAsync(workspace ?? Workspace, dataset ?? Dataset, document, kind, group, reason, Clock.GetUtcNow(), TestContext.Current.CancellationToken), workspace);

    public Task<long> CountAsync(string sql) => CompilationServer.CountAsync(Database, sql);

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }

    private IDatasetCatalog Catalog()
    {
        var catalog = Substitute.For<IDatasetCatalog>();
        catalog.ReadableAsync(Arg.Any<IReadOnlyCollection<DatasetId>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var current = WorkspaceScope.CurrentWorkspace;
            IReadOnlyList<SearchableDataset> found = [.. call.Arg<IReadOnlyCollection<DatasetId>>()
                .Where(dataset => _datasets.TryGetValue(dataset, out var owner) && owner == current)
                .Select(dataset => new SearchableDataset(dataset, _datasets[dataset], "Dataset", "en", "embed@main@scripted", 8, 0))];
            return Task.FromResult(found);
        });
        return catalog;
    }

    private IDocumentLifecycle Documents()
    {
        var documents = Substitute.For<IDocumentLifecycle>();
        documents.IndexedAsync(Arg.Any<DatasetId>(), Arg.Any<CancellationToken>()).Returns(_ =>
            Task.FromResult<IReadOnlyList<IndexedDocument>>([.. _chunks.Keys.Select(document => new IndexedDocument(document, 1, [], new DocumentStats(0, 0, 0)))]));
        return documents;
    }

    private IChunkStore ChunkStore()
    {
        var store = Substitute.For<IChunkStore>();
        store.ListAsync(Arg.Any<DatasetId>(), Arg.Any<DocumentId>(), Arg.Any<string?>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var offset = call.ArgAt<int>(4);
            var limit = call.ArgAt<int>(5);
            IReadOnlyList<ChunkView>? page = _chunks.TryGetValue(call.ArgAt<DocumentId>(1), out var chunks) ? [.. chunks.Skip(offset).Take(limit)] : null;
            return Task.FromResult(page);
        });
        return store;
    }

    /// <summary>The models of the harness: no chat model unless a test gives one, and nothing else.</summary>
    internal sealed class ChatModels : IScriptedModelResolver
    {
        /// <summary>The chat model handed out; none when null.</summary>
        public Func<Microsoft.Extensions.AI.IChatClient>? Chat { get; set; }

        /// <summary>The embedding model handed out; none when null.</summary>
        public Func<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>? Embeddings { get; set; }

        /// <summary>The features the chat models were asked for.</summary>
        public ConcurrentQueue<string> Features { get; } = new();

        public ValueTask<Microsoft.Extensions.AI.IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
        {
            Features.Enqueue(use.Feature);
            return Chat is { } chat ? ValueTask.FromResult(chat()) : throw None();
        }

        public ValueTask<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            Embeddings is { } embeddings ? ValueTask.FromResult(embeddings()) : throw None();

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw None();

        private static ModelResolutionException None() => new("No chat model in the harness.");
    }
}

/// <summary>
/// A document-scope compiler of <c>page_index</c> artifacts: one per heading of the chunks, citing them, with a summary
/// record. It records the settings it was given; it fails when told to.
/// </summary>
internal sealed class StubDocumentCompiler : IKnowledgeCompiler
{
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "stub.page_index",
        DisplayName = "Stub page index",
        ArtifactKind = ArtifactKinds.PageIndex,
        Scope = CompilationScope.Document,
        OptionsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"depth":{"type":"integer","minimum":1,"maximum":5},"globalRules":{"type":"string"}},"additionalProperties":false}"""),
    };

    public ConcurrentQueue<JsonElement?> Settings { get; } = new();

    public ConcurrentQueue<(TenantId Workspace, DatasetId Dataset, DocumentId? Document, bool HasModel, bool HasEmbeddings)> Seen { get; } = new();

    public int CacheHits { get; private set; }

    public bool Fails { get; set; }

    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        Settings.Enqueue(context.Settings);
        if (Fails)
        {
            throw new InvalidOperationException("The stub compiler failed.");
        }

        var chunks = new List<Chunk>();
        await foreach (var chunk in context.ReadChunksAsync(cancellationToken))
        {
            chunks.Add(chunk);
        }

        Seen.Enqueue((context.Workspace, context.Dataset, context.Document, context.ChatModel is not null, context.EmbeddingModel is not null));
        context.Progress.Report(new StageProgress("compile", 0.5, "Compiling the sections"));

        // A key the compiler wrote once and no longer does goes.
        await context.DeleteArtifactAsync("section/(stale)", cancellationToken);
        var written = 0;
        foreach (var section in chunks.GroupBy(chunk => chunk.HeadingPath.Count > 0 ? chunk.HeadingPath[0] : "(none)", StringComparer.Ordinal))
        {
            // The body of a section is cached by its content, as a compiler caches what a model made of it.
            var key = ContentHash.OfString(string.Join(' ', section.Select(chunk => chunk.Text)));
            if (await context.GetCachedAsync(key, cancellationToken) is { } cached)
            {
                CacheHits++;
            }
            else
            {
                cached = string.Join(' ', section.Select(chunk => chunk.Text));
                await context.SetCachedAsync(key, cached, cancellationToken);
            }

            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = $"section/{section.Key}",
                Title = section.Key,
                Body = cached,
                SourceChunkIds = [.. section.Select(chunk => chunk.Id)],
                Fields = new Dictionary<string, string>(StringComparer.Ordinal) { [CompiledRecords.Field] = "summary", ["summary"] = $"About {section.Key}, in synopsis" },
            }, cancellationToken);
            written++;
        }

        return new CompilationOutcome(written);
    }
}

/// <summary>
/// A dataset-scope compiler of <c>wiki</c> artifacts: one page per document in scope, citing its chunks; the documents
/// the plan removes have their page deleted. It records each plan, how many runs went on at once, and waits on a gate
/// when given one; it fails when told to.
/// </summary>
internal sealed class StubDatasetCompiler : IKnowledgeCompiler
{
    private int _running;

    private int _most;

    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "stub.wiki",
        DisplayName = "Stub wiki",
        ArtifactKind = ArtifactKinds.Wiki,
        Scope = CompilationScope.Dataset,
    };

    public ConcurrentQueue<CompilationPlan?> Plans { get; } = new();

    /// <summary>How many stored artifacts each run read back.</summary>
    public ConcurrentQueue<int> Stored { get; } = new();

    public int MostAtOnce => Volatile.Read(ref _most);

    public TaskCompletionSource? Gate { get; set; }

    public bool Fails { get; set; }

    /// <summary>What the keys of its pages start with; a long one is longer than the store keeps.</summary>
    public string KeyPrefix { get; set; } = "doc/";

    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var running = Interlocked.Increment(ref _running);
        int most;
        do
        {
            most = Volatile.Read(ref _most);
        }
        while (running > most && Interlocked.CompareExchange(ref _most, running, most) != most);

        try
        {
            Plans.Enqueue(context.Plan);
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            if (Fails)
            {
                throw new InvalidOperationException("The stub dataset compiler failed.");
            }

            var chunks = new List<Chunk>();
            await foreach (var chunk in context.ReadChunksAsync(cancellationToken))
            {
                chunks.Add(chunk);
            }

            foreach (var page in chunks.GroupBy(chunk => chunk.Fields.GetValueOrDefault("document_id")?.ToString() ?? "(none)", StringComparer.Ordinal))
            {
                await context.WriteArtifactAsync(new CompiledArtifact
                {
                    Key = $"{KeyPrefix}{page.Key}",
                    Title = page.First().HeadingPath is { Count: > 0 } path ? path[0] : page.Key,
                    Body = string.Join(' ', page.Select(chunk => chunk.Text)),
                    SourceChunkIds = [.. page.Select(chunk => chunk.Id)],
                }, cancellationToken);
            }

            foreach (var removed in context.Plan?.Removed ?? [])
            {
                await context.DeleteArtifactAsync($"doc/{removed}", cancellationToken);
            }

            // The pages it wrote, in order, each following the one before.
            var pages = chunks.Select(chunk => chunk.Fields.GetValueOrDefault("document_id")?.ToString() ?? "(none)").Distinct(StringComparer.Ordinal).ToList();
            for (var index = 1; index < pages.Count; index++)
            {
                await context.WriteEdgeAsync(new CompiledEdge { From = $"{KeyPrefix}{pages[index]}", To = $"{KeyPrefix}{pages[index - 1]}", Relation = "follows", SourceChunkIds = [] }, cancellationToken);
            }

            var stored = 0;
            await foreach (var _ in context.ReadArtifactsAsync(cancellationToken))
            {
                stored++;
            }

            Stored.Enqueue(stored);

            return new CompilationOutcome(chunks.Count);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

/// <summary>Compilation templates kept in memory, as the template store would resolve them.</summary>
internal sealed class CompilationTemplateStore : ITemplateResolver
{
    private readonly ConcurrentDictionary<Guid, ResolvedTemplate> _versions = new();

    public Guid Publish(object document)
    {
        var id = IdFactory.System.NewGuid();
        var name = "compiled-" + id.ToString("N")[..12];
        var identity = id.ToString("N") + id.ToString("N");
        _versions[id] = new ResolvedTemplate(new TemplateVersionId(id), TemplateKind.Compilation, name, 1, identity, JsonSerializer.SerializeToElement(document));
        return id;
    }

    public string ReferenceOf(Guid version) => $"{_versions[version].Name}@sha256:{_versions[version].Identity}";

    public Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken) =>
        Task.FromResult(_versions.Values.FirstOrDefault(found => reference == $"{found.Name}@sha256:{found.Identity}" || reference == found.Name) is { } template
            ? Result.Success(template)
            : Result.Failure<ResolvedTemplate>(Error.NotFound("template.not_found", $"There is no template '{reference}'.")));

    public Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken) =>
        Task.FromResult(_versions.TryGetValue(id.Value, out var template)
            ? Result.Success(template)
            : Result.Failure<ResolvedTemplate>(Error.NotFound("template.not_found", "There is no such template version.")));
}
