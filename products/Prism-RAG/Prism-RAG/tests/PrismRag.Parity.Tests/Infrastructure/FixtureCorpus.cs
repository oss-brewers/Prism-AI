using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Text;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Parity.Tests.Pipelines;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Retrieval;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using PrismRag.Testing.Plugins;

namespace PrismRag.Parity.Tests.Infrastructure;

/// <summary>
/// The fixture corpus (<c>tests/fixtures/corpus/documents</c>) as one dataset of the in-memory search store, for the
/// retrieval and tool parity tests. Its chunks are a fixture of their own, <c>parity/corpus/chunks.json</c>: recorded
/// from the General pipeline's parse and chunk stages, and read back from the file otherwise, so that the retrieval
/// fixtures do not depend on the code that parses. Each chunk is mapped to its search record by the platform's record
/// mapper, with the hash embedding of its text as its vector (the platform's embedder also blends in the vector of the
/// document's name; the hash model is no real model, so that step is left out).
/// </summary>
internal sealed class FixtureCorpus : IDisposable
{
    /// <summary>The width of the hash embeddings.</summary>
    public const int Dimensions = 64;

    /// <summary>The dataset's embedding model.</summary>
    public const string Model = "hash@main@scripted";

    private static readonly SemaphoreSlim _gate = new(1, 1);
    private static IReadOnlyList<CorpusDocument>? _documents;
    private readonly ServiceProvider _provider;

    private FixtureCorpus(IReadOnlyList<CorpusDocument> documents)
    {
        Documents = documents;
        Store = new InMemorySearchIndexProvider();
        Catalog.Datasets[Dataset] = new SearchableDataset(Dataset, PipelineCase.Workspace, "Corpus", "en", Model, Dimensions, 0)
        {
            MetadataFields = [new("file_name", "text"), new("product", "text"), new("doc_kind", "text", "The kind of document", ["release-notes", "specifications", "user-guide", "warranty"])],
        };
        foreach (var document in documents)
        {
            Catalog.Names[document.Id] = document.Name;
        }

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(PluginCatalogue.Now));
        services.AddSingleton<ISearchIndexProvider>(Store);
        services.AddSingleton<IDatasetCatalog>(Catalog);
        services.AddSingleton<ITransitionSetProvider>(new NoTransitions());
        services.AddSingleton<IPlatformModelResolver>(Models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(Models);
        var workspace = new CorpusWorkspace();
        services.AddSingleton<IWorkspaceContext>(workspace);
        services.AddSingleton<PrismRag.Abstractions.Access.IKnowledgeContext>(provider => new PrismRag.Testing.Infrastructure.WorkspaceKnowledgeContext(provider.GetRequiredService<IWorkspaceContext>()));
        services.AddSingleton<IKnowledgeContext>(workspace);
        services.AddSingleton<IAccessPrincipals>(new OwnerAccess());
        services.AddSingleton(new AnalyzerRegistry([new StandardTextAnalyzer()]));
        services.AddSingleton<ISettings>(new DefaultSettings());
        services.AddRetrievalModule(new ConfigurationBuilder().Build());
        _provider = services.BuildServiceProvider();
    }

    /// <summary>The corpus's one dataset.</summary>
    public static DatasetId Dataset { get; } = DatasetId.Parse("ds_0193f1a0000370008000000000000001");

    /// <summary>The documents and their chunks.</summary>
    public IReadOnlyList<CorpusDocument> Documents { get; }

    /// <summary>The search store.</summary>
    public InMemorySearchIndexProvider Store { get; }

    /// <summary>The dataset catalogue.</summary>
    public CorpusCatalog Catalog { get; } = new();

    /// <summary>Every model is the hash embedding model; chat and rerank models are those a test sets.</summary>
    public CorpusModels Models { get; } = new(Dimensions);

    /// <summary>The services of the Retrieval module over the store.</summary>
    public IServiceProvider Services => _provider;

    /// <summary>The corpus indexed in a new in-memory store.</summary>
    public static async Task<FixtureCorpus> CreateAsync(CancellationToken cancellationToken)
    {
        var corpus = new FixtureCorpus(await DocumentsAsync(cancellationToken));
        await corpus.Store.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), cancellationToken);
        var records = new List<IndexRecord>();
        foreach (var document in corpus.Documents)
        {
            var context = new DocumentIndexContext(document.Id, PipelineCase.Workspace, Dataset, document.Name, Enabled: true, Priority: 0, "en", Model, Dimensions, ActiveGeneration: 1)
            {
                Metadata = MetadataOf(document.Name),
            };
            records.AddRange(document.Chunks.Select(chunk => PlatformInternals.MapRecord(chunk, corpus.Models.Generator.Embed(chunk.Text), context, 1, PluginCatalogue.Now)));
        }

        await corpus.Store.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(records, cancellationToken);
        return corpus;
    }

    public void Dispose() => _provider.Dispose();

    /// <summary>
    /// A corpus document's metadata, as a dataset with the built-in <c>file_name</c> and two generated fields would have
    /// it: the product and the kind of document, both read from the file's name (<c>{product}-{kind}.{extension}</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, JsonElement> MetadataOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var kind = new[] { "release-notes", "specifications", "user-guide", "warranty" }.Single(candidate => stem.EndsWith(candidate, StringComparison.Ordinal));
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["file_name"] = JsonSerializer.SerializeToElement(name),
            ["product"] = JsonSerializer.SerializeToElement(stem[..^(kind.Length + 1)]),
            ["doc_kind"] = JsonSerializer.SerializeToElement(kind),
        };
    }

    // The corpus's chunks: recorded from the General pipeline when recording, read from their fixture otherwise.
    private static async Task<IReadOnlyList<CorpusDocument>> DocumentsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_documents is not null)
            {
                return _documents;
            }

            var path = Path.Combine(ParityFixture.ParityRoot, "corpus", "chunks.json");
            if (ParityFixture.Recording)
            {
                _documents = await ChunkAsync(cancellationToken);
                ParityFixture.Verify("corpus/chunks.json", new JsonObject
                {
                    ["pipeline"] = "general",
                    ["documents"] = new JsonArray([.. _documents.Select(document => (JsonNode?)new JsonObject
                    {
                        ["name"] = document.Name,
                        ["id"] = document.Id.ToString(),
                        ["chunks"] = new JsonArray([.. document.Chunks.Select(chunk => JsonSerializer.SerializeToNode(chunk, JsonSerializerOptions.Web))]),
                    })]),
                });
            }
            else
            {
                var fixture = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken))!;
                _documents = [.. fixture["documents"]!.AsArray().Select(document => new CorpusDocument(
                    document!["name"]!.GetValue<string>(),
                    DocumentId.Parse(document["id"]!.GetValue<string>()),
                    [.. document["chunks"]!.AsArray().Select(chunk => chunk.Deserialize<Chunk>(JsonSerializerOptions.Web)!)]))];
            }

            return _documents;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Every corpus document through the General pipeline's parse and chunk stages, in the order of their names.</summary>
    public static async Task<IReadOnlyList<CorpusDocument>> ChunkAsync(CancellationToken cancellationToken)
    {
        using var catalogue = new PluginCatalogue();
        IPipelineChunkingPath path = new PlatformPipelineChunkingPath(catalogue);
        var names = Directory.GetFiles(Path.Combine(ParityFixture.FixturesRoot, "corpus", "documents")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        var documents = new List<CorpusDocument>();
        for (var index = 0; index < names.Count; index++)
        {
            var id = $"doc_0193f1a0000370008000{index + 1:x12}";
            var run = await path.RunAsync(new PipelineCase("general", $"corpus/documents/{names[index]}", id), cancellationToken);
            documents.Add(new CorpusDocument(names[index]!, DocumentId.Parse(id), run.Chunks));
        }

        return documents;
    }
}

/// <summary>A corpus document and its chunks.</summary>
internal sealed record CorpusDocument(string Name, DocumentId Id, IReadOnlyList<Chunk> Chunks);

/// <summary>The corpus's dataset, readable, with the names of its documents.</summary>
internal sealed class CorpusCatalog : IDatasetCatalog
{
    public Dictionary<DatasetId, SearchableDataset> Datasets { get; } = [];

    public Dictionary<DocumentId, string> Names { get; } = [];

    public Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. datasets.Distinct().Where(Datasets.ContainsKey).Select(id => Datasets[id])]);

    public Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<DocumentId, string>>(documents.Where(Names.ContainsKey).ToDictionary(id => id, id => Names[id]));

    public Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. Datasets.Values]);

    public Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. Datasets.Values.Where(dataset => names.Contains(dataset.Name, StringComparer.OrdinalIgnoreCase))]);
}

/// <summary>Every embedding model is the hash generator; the chat and rerank models are those a test sets, none otherwise.</summary>
internal sealed class CorpusModels(int dimensions) : IPlatformModelResolver
{
    public HashEmbeddingGenerator Generator { get; } = new(dimensions);

    public IChatClient? Chat { get; set; }

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IEmbeddingGenerator<string, Embedding<float>>>(Generator);

    public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        Chat is { } chat ? ValueTask.FromResult(chat) : throw new ModelResolutionException("No chat model is configured.");

    public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        throw new ModelResolutionException("No rerank model is configured.");

    public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;
}

internal sealed class NoTransitions : ITransitionSetProvider
{
    public Task<TransitionSet> GetAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(TransitionSet.Empty);
}

internal sealed class OwnerAccess : IAccessPrincipals
{
    private readonly CallerAccess _caller = new(UserId.Parse("usr_0193f1a0000370008000000000000001"), WorkspaceRole.Owner, []);

    public Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken) => Task.FromResult(_caller);
}

internal sealed class CorpusWorkspace : IWorkspaceContext, IKnowledgeContext
{
    public WorkspaceId? Current => PipelineCase.Workspace;

    public UserId? User => null;

    public WorkspaceRole? Role => null;

    public bool IsSystem => false;

    public KnowledgePrincipal? Principal => Current is { } tenant ? new KnowledgePrincipal(tenant, "test", PrincipalKind.User) : null;
}

/// <summary>Every setting at its default, standing for the Platform module.</summary>
internal sealed class DefaultSettings : ISettings
{
    private readonly ConcurrentDictionary<(string Name, WorkspaceId? Workspace), object?> _values = [];

    public Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) =>
        Task.FromResult(_values.TryGetValue((key.Name, workspace), out var value) ? (T)value! : key.Default);

    public Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        _values[(key.Name, workspace)] = value;
        return Task.FromResult(Result.Success());
    }
}
