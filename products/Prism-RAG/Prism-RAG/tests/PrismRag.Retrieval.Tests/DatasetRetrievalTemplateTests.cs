using PrismRag.Abstractions.Retrieval;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>A dataset's retrieval template (design 07, section 4.6), which a request that names none takes.</summary>
[Trait("Category", "Unit")]
public sealed class DatasetRetrievalTemplateTests
{
    private static readonly TenantId _tenant = TenantId.New();
    private static readonly DatasetId _graph = DatasetId.New();
    private static readonly DatasetId _alsoGraph = DatasetId.New();
    private static readonly DatasetId _plain = DatasetId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Catalog _catalog = new(
    [
        new SearchableDataset(_graph, _tenant, "Contracts", "en", "main/embed", 64, 0) { RetrievalTemplate = "builtin/graph@1" },
        new SearchableDataset(_alsoGraph, _tenant, "Cases", "en", "main/embed", 64, 0) { RetrievalTemplate = "builtin/graph@1" },
        new SearchableDataset(_plain, _tenant, "Notes", "en", "main/embed", 64, 0),
    ]);

    [Fact]
    public async Task Datasets_that_share_a_retrieval_template__give_it_to_a_request_that_names_none()
    {
        var request = await DatasetRetrievalTemplate.WithDefaultAsync(new RetrievalRequest("Who signed?", [_graph, _alsoGraph]), _catalog, Cancellation);

        request.Template.Should().Be("builtin/graph@1");
    }

    [Fact]
    public async Task A_request_with_a_template_or_a_strategy__or_datasets_without_one_shared_template__is_left_as_it_is()
    {
        var named = await DatasetRetrievalTemplate.WithDefaultAsync(new RetrievalRequest("q", [_graph]) { Template = "builtin/hybrid@1" }, _catalog, Cancellation);
        var strategy = await DatasetRetrievalTemplate.WithDefaultAsync(new RetrievalRequest("q", [_graph]) { Strategy = "hybrid" }, _catalog, Cancellation);
        var mixed = await DatasetRetrievalTemplate.WithDefaultAsync(new RetrievalRequest("q", [_graph, _plain]), _catalog, Cancellation);
        var unseen = await DatasetRetrievalTemplate.WithDefaultAsync(new RetrievalRequest("q", [DatasetId.New()]), _catalog, Cancellation);

        named.Template.Should().Be("builtin/hybrid@1");
        strategy.Template.Should().BeNull("a strategy named is the request's own choice");
        mixed.Template.Should().BeNull("a dataset without a template leaves the request to its own settings");
        unseen.Template.Should().BeNull();
    }

    private sealed class Catalog(IReadOnlyList<SearchableDataset> datasets) : IDatasetCatalog
    {
        public Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> ids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SearchableDataset>>([.. datasets.Where(dataset => ids.Contains(dataset.Id))]);

        public Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SearchableDataset>>([]);

        public Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<DocumentId, string>>(new Dictionary<DocumentId, string>());

        public Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) => Task.FromResult(datasets);
    }
}
