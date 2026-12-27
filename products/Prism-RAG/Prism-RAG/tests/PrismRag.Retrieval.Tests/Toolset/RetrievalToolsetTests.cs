using Microsoft.AspNetCore.DataProtection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Documents;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Reading;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Tests.Toolset;

/// <summary>The operations of agentic retrieval in the Retrieval module (C1.6).</summary>
[Trait("Category", "Unit")]
public sealed class RetrievalToolsetTests
{
    private static readonly DatasetId _dataset = DatasetId.New();
    private static readonly DocumentId _open = DocumentId.New();
    private static readonly DocumentId _restricted = DocumentId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_search__merges_its_queries_by_best_relevance__and_keeps_the_limit()
    {
        var reader = new Reader();
        reader.Keyword["alpha"] = [Hit("c1", 0.4), Hit("c2", 0.9)];
        reader.Keyword["beta"] = [Hit("c1", 0.8), .. Enumerable.Range(10, 30).Select(i => Hit($"x{i}", 0.1))];
        var toolset = new RetrievalToolset(reader, []);

        var found = await toolset.SearchKeywordAsync(new ChunkScope([_dataset]), ["alpha", "beta", "Alpha"], Cancellation);

        Assert.True(found.IsSuccess);
        Assert.Equal(["c2", "c1"], found.Value.Take(2).Select(hit => hit.Chunk.Id));
        Assert.Equal(0.8, found.Value[1].Chunk.Relevance);
        Assert.Equal(RetrievalToolLimits.MaximumPassages, found.Value.Count);
        Assert.Equal(2, reader.KeywordCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task A_search_with_no_query_or_too_many__is_refused(int count)
    {
        var found = await new RetrievalToolset(new Reader(), []).SearchKeywordAsync(new ChunkScope([_dataset]), [.. Enumerable.Range(0, count).Select(i => $"q{i}")], Cancellation);

        Assert.Equal(RetrievalToolErrors.QueriesInvalid, found.Error.Code);
    }

    [Fact]
    public async Task A_kind_of_search_the_store_does_not_offer__is_refused()
    {
        var found = await new RetrievalToolset(new Reader { Modes = ChunkSearchModes.Keyword }, []).SearchSemanticAsync(new ChunkScope([_dataset]), ["x"], Cancellation);

        Assert.Equal(RetrievalToolErrors.ModeUnavailable, found.Error.Code);
    }

    [Fact]
    public async Task Grep_read_and_metadata__check_their_arguments()
    {
        var toolset = new RetrievalToolset(new Reader(), []);

        Assert.Equal(RetrievalToolErrors.PatternMissing, (await toolset.GrepAsync(new ChunkScope([_dataset]), " ", Cancellation)).Error.Code);
        Assert.Equal(RetrievalToolErrors.ChunksInvalid, (await toolset.ReadChunksAsync(new ChunkScope([_dataset]), _open, [], 1, Cancellation)).Error.Code);
        Assert.Equal(RetrievalToolErrors.ChunksInvalid, (await toolset.ReadChunksAsync(new ChunkScope([_dataset]), _open, [.. Enumerable.Range(0, 21).Select(i => $"c{i}")], 1, Cancellation)).Error.Code);
        Assert.Equal(RetrievalToolErrors.ConditionsInvalid, (await toolset.SearchMetadataAsync(new ChunkScope([_dataset]), [new MetadataCondition("", "is", null)], null, Cancellation)).Error.Code);
    }

    [Fact]
    public async Task A_read__clamps_the_neighbours()
    {
        var reader = new Reader();

        await new RetrievalToolset(reader, []).ReadChunksAsync(new ChunkScope([_dataset]), _open, ["c1"], 50, Cancellation);

        Assert.Equal(RetrievalToolLimits.MaximumNeighbours, reader.LastNeighbours);
    }

    [Fact]
    public async Task Navigation__shows_only_documents_the_caller_may_read__and_is_refused_without_compiled_knowledge()
    {
        var reader = new Reader();
        var navigation = new Navigation([new NavigatedDocument(_dataset, _open, "Open", [], 1), new NavigatedDocument(_dataset, _restricted, "Restricted", [], 1)]);
        var toolset = new RetrievalToolset(reader, [navigation]);

        var routed = await toolset.NavigateTreeAsync(new ChunkScope([_dataset]), "contracts", Cancellation);
        var structure = await toolset.NavigateStructureAsync(new ChunkScope([_dataset]), _restricted, null, Cancellation);
        var none = await new RetrievalToolset(reader, []).NavigateTreeAsync(new ChunkScope([_dataset]), "contracts", Cancellation);

        Assert.Equal([_open], routed.Value.Select(found => found.Document));
        Assert.Equal(RetrievalToolErrors.DocumentUnreadable, structure.Error.Code);
        Assert.Equal(RetrievalToolErrors.NavigationUnavailable, none.Error.Code);
    }

    [Fact]
    public async Task Graph_neighbours__gives_the_named_entities_with_their_relations__and_refuses_without_a_graph_or_a_query()
    {
        var toolset = new RetrievalToolset(new Reader(), [new GraphNavigation()]);

        var found = await toolset.GraphNeighboursAsync(new ChunkScope([_dataset]), "leave", 5, Cancellation);
        var empty = await toolset.GraphNeighboursAsync(new ChunkScope([_dataset]), " ", 1, Cancellation);
        var none = await new RetrievalToolset(new Reader(), []).GraphNeighboursAsync(new ChunkScope([_dataset]), "leave", 1, Cancellation);

        Assert.Equal(["Annual leave"], found.Value.Entities.Select(entity => entity.Name));
        Assert.Equal(["approved by"], found.Value.Relations.Select(relation => relation.Relation));
        Assert.Equal(2, found.Value.Relations[0].Depth);
        Assert.Equal(RetrievalToolErrors.QueryMissing, empty.Error.Code);
        Assert.Equal(RetrievalToolErrors.NavigationUnavailable, none.Error.Code);
    }

    internal static ChunkHit Hit(string id, double relevance) =>
        new(new RankedChunk(id, "chunk", id, null, _open, "Open", _dataset, [], null, null, [], null, null, relevance, 0, 0, 0), 0, id);

    /// <summary>A chunk reader that hides the restricted document, as the access lists would.</summary>
    private sealed class Reader : IChunkReader
    {
        public ChunkSearchModes Modes { get; init; } = ChunkSearchModes.Keyword | ChunkSearchModes.Semantic;

        public Dictionary<string, IReadOnlyList<ChunkHit>> Keyword { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int KeywordCalls { get; private set; }

        public int LastNeighbours { get; private set; }

        private static Result<IReadOnlyList<ChunkHit>> Ok(IReadOnlyList<ChunkHit> hits) => Result.Success(hits);

        public Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken) => Task.FromResult<Result<IReadOnlyList<ChunkHit>>>(Array.Empty<ChunkHit>());

        public Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken)
        {
            KeywordCalls++;
            IReadOnlyList<ChunkHit> hits = Keyword.TryGetValue(query, out var known) ? known : [];
            Result<IReadOnlyList<ChunkHit>> result = Ok(hits);
            return Task.FromResult(result);
        }

        public Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => Task.FromResult<Result<IReadOnlyList<ChunkHit>>>(Array.Empty<ChunkHit>());

        public Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken)
        {
            LastNeighbours = neighbours;
            Result<ChunkListing> result = document == _restricted
                ? Result.Failure<ChunkListing>(Error.NotFound(RetrievalErrors.DocumentNotFound, "not found"))
                : Result.Success(new ChunkListing(document, "Open", 0, []));
            return Task.FromResult(result);
        }

        public Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken) => Task.FromResult<Result<IReadOnlyList<DocumentMatch>>>(Array.Empty<DocumentMatch>());
    }

    private sealed class Navigation(IReadOnlyList<NavigatedDocument> routed) : INavigationService
    {
        public Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken) => Task.FromResult(routed);

        public Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken) => Task.FromResult<DocumentStructure?>(null);

        public Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GraphNeighbourhood>>([]);
    }

    private sealed class GraphNavigation : INavigationService
    {
        public Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<NavigatedDocument>>([]);

        public Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken) => Task.FromResult<DocumentStructure?>(null);

        public Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GraphNeighbourhood>>([]);

        public Task<IReadOnlyList<GraphEntity>> EntitiesAsync(IReadOnlyList<DatasetId> datasets, string? query, IReadOnlyList<string>? keys, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GraphEntity>>([new GraphEntity(_dataset, "entity/annual-leave", "Annual leave", "policy", "Paid time off.")]);

        // Answers at the depth asked, so the test sees the clamp.
        public Task<IReadOnlyList<GraphRelation>> RelationsAsync(DatasetId dataset, string key, int depth, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GraphRelation>>([new GraphRelation(key, "entity/manager", "approved by", 3, depth)]);
    }
}


/// <summary>Signed, expiring passage handles (C1.6).</summary>
[Trait("Category", "Unit")]
public sealed class PassageRefTests
{
    private readonly WorkspaceId _tenant = WorkspaceId.New();

    [Fact]
    public void A_handle__resolves_to_its_passage()
    {
        var refs = Refs(_tenant, out _);
        var passage = new PassageRef(_tenant, DatasetId.New(), DocumentId.New(), "c-17");

        var resolved = refs.Resolve(refs.Issue(passage));

        Assert.True(resolved.IsSuccess);
        Assert.Equal(passage, resolved.Value);
    }

    [Fact]
    public void A_forged_or_garbled_handle__is_refused()
    {
        var refs = Refs(_tenant, out _);
        var handle = refs.Issue(new PassageRef(_tenant, DatasetId.New(), DocumentId.New(), "c1"));

        Assert.Equal(PassageRefErrors.Invalid, refs.Resolve(handle[..^4] + "AAAA").Error.Code);
        Assert.Equal(PassageRefErrors.Invalid, refs.Resolve("pr_nonsense").Error.Code);
        Assert.Equal(PassageRefErrors.Invalid, refs.Resolve(null).Error.Code);
    }

    [Fact]
    public void An_expired_handle__is_refused()
    {
        var refs = Refs(_tenant, out _);
        var handle = refs.Issue(new PassageRef(_tenant, DatasetId.New(), DocumentId.New(), "c1"), TimeSpan.FromMilliseconds(-1));

        Assert.Equal(PassageRefErrors.Invalid, refs.Resolve(handle).Error.Code);
    }

    [Fact]
    public void A_handle_of_another_tenant__is_refused()
    {
        var provider = new EphemeralDataProtectionProvider();
        var issued = new PassageRefService(provider, new Context(_tenant)).Issue(new PassageRef(_tenant, DatasetId.New(), DocumentId.New(), "c1"));

        var elsewhere = new PassageRefService(provider, new Context(WorkspaceId.New())).Resolve(issued);

        Assert.Equal(PassageRefErrors.Foreign, elsewhere.Error.Code);
    }

    private static PassageRefService Refs(WorkspaceId tenant, out IDataProtectionProvider provider)
    {
        provider = new EphemeralDataProtectionProvider();
        return new PassageRefService(provider, new Context(tenant));
    }

    private sealed class Context(WorkspaceId tenant) : IKnowledgeContext
    {
        public WorkspaceId? Current => tenant;

        public UserId? User => null;

        public KnowledgePrincipal? Principal => new(tenant, "test", PrincipalKind.User);

        public bool IsSystem => false;
    }
}
