using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using PrismRag.Testing.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Retrieval.Tests;

/// <summary>The datasets of a test, each readable unless hidden, and the names of their documents.</summary>
internal sealed class FakeCatalog : IDatasetCatalog
{
    public Dictionary<DatasetId, SearchableDataset> Datasets { get; } = [];

    public HashSet<DatasetId> Hidden { get; } = [];

    public Dictionary<DocumentId, string> Names { get; } = [];

    public Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. datasets.Distinct().Where(id => !Hidden.Contains(id) && Datasets.ContainsKey(id)).Select(id => Datasets[id])]);

    public Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<DocumentId, string>>(documents.Where(Names.ContainsKey).ToDictionary(id => id, id => Names[id]));

    public Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. Datasets.Values]);

    public Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchableDataset>>([.. Datasets.Values.Where(dataset => !Hidden.Contains(dataset.Id) && names.Contains(dataset.Name, StringComparer.OrdinalIgnoreCase))]);
}

/// <summary>A transition set a test sets, with the number of times it was read.</summary>
internal sealed class FakeTransitions : ITransitionSetProvider
{
    public TransitionSet Set { get; set; } = TransitionSet.Empty;

    public int Reads { get; private set; }

    public Task<TransitionSet> GetAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Set);
    }
}

/// <summary>The caller's access for document access lists, which a test sets.</summary>
internal sealed class FakeAccess : IAccessPrincipals
{
    public CallerAccess Caller { get; set; } = new(TestSubjects.New(), WorkspaceRole.Owner, []);

    public Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken) => Task.FromResult(Caller);
}

internal sealed class FakeWorkspace(TenantId workspace) : IWorkspaceContext, IKnowledgeContext
{
    public TenantId? Current => workspace;

    public string? User => null;

    public WorkspaceRole? Role => null;

    public bool IsSystem => false;

    public KnowledgePrincipal? Principal => Current is { } tenant ? new KnowledgePrincipal(tenant, "test", PrincipalKind.User) : null;
}

/// <summary>Every embedding model is the hash generator of the width given; it can be made unavailable.</summary>
internal sealed class QueryModels(int dimensions) : IScriptedModelResolver
{
    public HashEmbeddingGenerator Generator { get; } = new(dimensions);

    public bool Unavailable { get; set; }

    public ConcurrentQueue<ModelRef?> Resolved { get; } = new();

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Resolved.Enqueue(model);
        return Unavailable
            ? throw new ModelResolutionException("The instance main was deleted.")
            : ValueTask.FromResult<IEmbeddingGenerator<string, Embedding<float>>>(Generator);
    }

    public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>The chat model of the query steps; none unless the test sets one.</summary>
    public IChatClient? Chat { get; set; }

    /// <summary>The rerank model; none unless the test sets one.</summary>
    public IReranker? Reranker { get; set; }

    /// <summary>The model uses asked for, in order.</summary>
    public ConcurrentQueue<ModelUse> Uses { get; } = new();

    public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Uses.Enqueue(use);
        return Chat is { } chat ? ValueTask.FromResult(chat) : throw new ModelResolutionException("No chat model is configured.");
    }

    public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Uses.Enqueue(use);
        return Reranker is { } reranker ? ValueTask.FromResult(reranker) : throw new ModelResolutionException("No rerank model is configured.");
    }

    public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

}

/// <summary>A search store that records the searches made of it.</summary>
internal sealed class RecordingSearch(ISearchIndexProvider inner) : ISearchIndexProvider
{
    public ConcurrentQueue<SearchRequest> Searches { get; } = new();

    public string Key => inner.Key;

    public SearchCapabilities Capabilities => inner.Capabilities;

    public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => inner.EnsureCollectionAsync(spec, cancellationToken);

    public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => inner.DropCollectionAsync(name, cancellationToken);

    public ISearchIndex GetIndex(CollectionName name) => new Index(inner.GetIndex(name), Searches);

    public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => inner.GetStatsAsync(name, cancellationToken);

    private sealed class Index(ISearchIndex inner, ConcurrentQueue<SearchRequest> searches) : ISearchIndex
    {
        public Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken) => inner.UpsertAsync(records, cancellationToken);

        public Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken) => inner.DeleteAsync(scope, filter, cancellationToken);

        public Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken) => inner.PatchAsync(scope, filter, patch, cancellationToken);

        public Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken) => inner.GetAsync(scope, recordId, fields, cancellationToken);

        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
        {
            searches.Enqueue(request);
            return inner.SearchAsync(request, cancellationToken);
        }

        public IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken cancellationToken) => inner.ScanAsync(request, cancellationToken);

        public Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken) => inner.FacetAsync(request, cancellationToken);
    }
}

/// <summary>A chunk to seed: its text and where it sits; the vector is the hash embedding of its text.</summary>
internal sealed record Seed(string Id, string Text, DocumentId? Document = null, string? Title = null, string? Keywords = null, string Kind = "text", int Ordinal = 0, bool Available = true, int Generation = 1, DatasetId? Dataset = null, float[]? Vector = null)
{
    /// <summary>The record's metadata, as the indexer writes it.</summary>
    public IReadOnlyDictionary<string, object?>? Metadata { get; init; }

    /// <summary>The principals of the record's document access list, as the indexer writes them (FR-CON-011); none for an open document.</summary>
    public IReadOnlyList<string>? Acl { get; init; }

    /// <summary>The documents a compiled record, such as an entity, rests on (C5.4).</summary>
    public IReadOnlyList<DocumentId>? SourceDocuments { get; init; }

    /// <summary>The record id of the parent of a child chunk.</summary>
    public string? Parent { get; init; }

    /// <summary>The record's share of its dataset's priority.</summary>
    public double? Share { get; init; }
}

/// <summary>
/// The Retrieval module over an in-memory search store (with the capabilities given masked), the standard analyser,
/// the hash embedding model, and a catalogue with one English dataset of that model.
/// </summary>
internal sealed class RetrievalHarness : IDisposable
{
    public const int Dimensions = 16;

    public const string Model = "hash@main@scripted";

    private readonly ServiceProvider _provider;

    public RetrievalHarness(SearchCapabilities masked = SearchCapabilities.None, Action<IServiceCollection>? configure = null, Dictionary<string, string?>? settings = null)
    {
        Store = new InMemorySearchIndexProvider(masked);
        Search = new RecordingSearch(Store);
        Catalog.Datasets[Dataset] = new SearchableDataset(Dataset, Workspace, "Handbook", "en", Model, Dimensions, 0);
        var services = new ServiceCollection();
        services.AddSingleton<ISearchIndexProvider>(Search);
        services.AddSingleton<IDatasetCatalog>(Catalog);
        services.AddSingleton<ITransitionSetProvider>(Transitions);
        services.AddSingleton<IScriptedModelResolver>(Models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IScriptedModelResolver>());
        services.AddSingleton<IWorkspaceContext>(new FakeWorkspace(Workspace));
        services.AddSingleton<PrismRag.Abstractions.Access.IKnowledgeContext>(provider => new PrismRag.Testing.Infrastructure.WorkspaceKnowledgeContext(provider.GetRequiredService<IWorkspaceContext>()));
        services.AddSingleton<IAccessPrincipals>(Access);
        services.AddSingleton(Analysis.Analyzers);
        services.AddSingleton<ISettings>(new FakeSettings());
        services.AddRetrievalModule(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build());
        configure?.Invoke(services);
        _provider = services.BuildServiceProvider();
        Store.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), CancellationToken.None).GetAwaiter().GetResult();
    }

    public TenantId Workspace { get; } = TenantId.New();

    public DatasetId Dataset { get; } = DatasetId.New();

    public DocumentId Document { get; } = DocumentId.New();

    public InMemorySearchIndexProvider Store { get; }

    public RecordingSearch Search { get; }

    public FakeCatalog Catalog { get; } = new();

    public FakeTransitions Transitions { get; } = new();

    public QueryModels Models { get; } = new(Dimensions);

    /// <summary>Who the caller is for document access lists; a workspace owner, who sees every document, unless a test says.</summary>
    public FakeAccess Access { get; } = new();

    public IServiceProvider Services => _provider;

    public IndexRecord Record(Seed seed)
    {
        var document = seed.Document ?? Document;
        Catalog.Names.TryAdd(document, $"{document}.txt");
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Text] = seed.Text,
            [IndexFields.Kind] = seed.Kind,
            [IndexFields.Ordinal] = seed.Ordinal,
            [IndexFields.Available] = seed.Available,
            [IndexFields.Priority] = 0.0,
            [IndexFields.Pages] = new[] { 1 },
            [IndexFields.HeadingPath] = new[] { "Chapter" },
        };
        if (seed.Title is not null)
        {
            fields[IndexFields.Title] = seed.Title;
        }

        if (seed.Keywords is not null)
        {
            fields[IndexFields.Keywords] = new[] { seed.Keywords };
        }

        if (seed.Metadata is not null)
        {
            fields[IndexFields.Metadata] = System.Text.Json.JsonSerializer.SerializeToElement(seed.Metadata);
        }

        if (seed.Parent is not null)
        {
            fields[IndexFields.ParentId] = seed.Parent;
        }

        if (seed.Share is { } share)
        {
            fields[IndexFields.Share] = share;
        }

        if (DocumentAccess.Field(seed.Acl) is { } principals)
        {
            fields[IndexFields.AclPrincipals] = principals;
        }

        if (seed.SourceDocuments is { } sources)
        {
            fields[IndexFields.SourceDocuments] = sources.Select(source => source.ToString()).ToArray();
        }

        return new IndexRecord
        {
            Id = seed.Id,
            Workspace = Workspace,
            Dataset = seed.Dataset ?? Dataset,
            Document = document,
            Generation = seed.Generation,
            Fields = fields,
            Vector = seed.Vector ?? Models.Generator.Embed(seed.Text),
        };
    }

    public Task SeedAsync(params Seed[] seeds) =>
        Store.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync([.. seeds.Select(Record)], TestContext.Current.CancellationToken);

    public async Task<Result<RetrievalResponse>> RetrieveAsync(string question, Func<RetrievalRequest, RetrievalRequest>? change = null)
    {
        await using var scope = _provider.CreateAsyncScope();
        var request = new RetrievalRequest(question, [Dataset]);
        return await scope.ServiceProvider.GetRequiredService<IRetrievalService>().RetrieveAsync(change?.Invoke(request) ?? request, TestContext.Current.CancellationToken);
    }

    public async Task<RetrievalResponse> ResponseAsync(string question, Func<RetrievalRequest, RetrievalRequest>? change = null)
    {
        var result = await RetrieveAsync(question, change);
        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        return result.Value;
    }

    public void Dispose() => _provider.Dispose();
}
