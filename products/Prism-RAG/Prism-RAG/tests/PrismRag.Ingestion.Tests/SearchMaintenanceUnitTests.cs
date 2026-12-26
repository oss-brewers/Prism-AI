using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Maintenance;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Unit")]
public sealed class SearchMaintenanceUnitTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void A_sample_and_its_copy__point_the_same_way_or_not()
    {
        SearchMaintenance.SameDirection([1, 0], [2, 0]).Should().BeTrue("a store of cosine distance keeps the vector at unit length");
        SearchMaintenance.SameDirection([1, 0], [0, 1]).Should().BeFalse();
        SearchMaintenance.SameDirection([1, 0], [1, 0, 0]).Should().BeFalse();
        SearchMaintenance.SameDirection([], []).Should().BeTrue();
        SearchMaintenance.SameDirection([0, 0], [0, 0]).Should().BeTrue();
        SearchMaintenance.SameDirection([0, 0], [1, 0]).Should().BeFalse();
        SearchMaintenance.SameDirection([1, 0], [0, 0]).Should().BeFalse();
    }

    [Fact]
    public async Task A_model__must_be_written_as_a_reference_and_be_an_embedding_model_of_a_known_width()
    {
        var models = new Models();

        (await SearchMaintenance.EmbeddingModelAsync(models, null, Cancellation)).Error.Code.Should().Be(ModelsErrorCodes.ReferenceInvalid);
        (await SearchMaintenance.EmbeddingModelAsync(models, "not a reference", Cancellation)).Error.Code.Should().Be(ModelsErrorCodes.ReferenceInvalid);
        (await SearchMaintenance.EmbeddingModelAsync(models, "chat@main@scripted", Cancellation)).Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        (await SearchMaintenance.EmbeddingModelAsync(models, "widthless@main@scripted", Cancellation)).Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        (await SearchMaintenance.EmbeddingModelAsync(models, "gone@main@scripted", Cancellation)).Error.Code.Should().Be(ModelsErrorCodes.ProviderUnavailable);
        (await SearchMaintenance.EmbeddingModelAsync(models, "embed@main@scripted", Cancellation)).Value.Should().Be(("embed@main@scripted", 32));
    }

    [Fact]
    public void A_target__must_be_another_enabled_store()
    {
        var services = new ServiceCollection().AddKeyedSingleton<ISearchIndexProvider>("qdrant", new Store("qdrant")).BuildServiceProvider();
        var current = new Store("postgres");

        SearchMaintenance.CheckTarget(services, current, " ")!.Code.Should().Be(SearchMaintenanceErrorCodes.Invalid);
        SearchMaintenance.CheckTarget(services, current, "postgres")!.Code.Should().Be(SearchMaintenanceErrorCodes.SameStore);
        SearchMaintenance.CheckTarget(services, current, "elasticsearch")!.Code.Should().Be(SearchMaintenanceErrorCodes.UnknownTarget);
        SearchMaintenance.CheckTarget(services, current, "qdrant").Should().BeNull();
        new DatasetVerification(DatasetId.New(), WorkspaceId.New(), 2, 2, 1, 0).Matches.Should().BeTrue();
        new DatasetVerification(DatasetId.New(), WorkspaceId.New(), 2, 1, 1, 0).Matches.Should().BeFalse();
        new DatasetVerification(DatasetId.New(), WorkspaceId.New(), 2, 2, 1, 1).Matches.Should().BeFalse();
    }

    private sealed class Store(string key) : ISearchIndexProvider
    {
        public string Key => key;

        public SearchCapabilities Capabilities => SearchCapabilities.None;

        public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ISearchIndex GetIndex(CollectionName name) => throw new NotSupportedException();

        public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // Models by name: an embedding model of 32 dimensions, one without a width, a chat model, one whose gateway is away, and one that cannot be resolved.
    internal sealed class Models : IPlatformModelResolver
    {
        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => model.Model switch
        {
            "embed" => ValueTask.FromResult(new ModelDescriptor(model.Model, ModelCapabilities.Embedding, EmbeddingDimensions: 32)),
            "widthless" => ValueTask.FromResult(new ModelDescriptor(model.Model, ModelCapabilities.Embedding)),
            "chat" => ValueTask.FromResult(new ModelDescriptor(model.Model, ModelCapabilities.Chat)),
            "away" => throw new PrismRag.Abstractions.Errors.TransientPortException("The model gateway cannot be reached."),
            _ => throw new ModelResolutionException(Error.Unexpected(ModelsErrorCodes.ProviderUnavailable, "The instance is gone.")),
        };

        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;
    }
}
