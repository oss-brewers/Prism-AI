using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Agents;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>A model gateway that hands out the clients a test gives it, and describes every model alike.</summary>
internal sealed class FakeModels(IChatClient? chat = null, IReranker? reranker = null) : IPlatformModelResolver
{
    public ModelDescriptor Descriptor { get; init; } = new("scripted", ModelCapabilities.Chat, ContextWindow: 100_000);

    public List<(ModelRef? Model, ModelUse Use)> Asked { get; } = [];

    public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Asked.Add((model, use));
        return new(chat ?? throw new ModelResolutionException(Error.NotFound("model.not_configured", "No chat model is configured.")));
    }

    public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Asked.Add((model, use));
        return new(reranker ?? throw new ModelResolutionException(Error.NotFound("model.not_configured", "No rerank model is configured.")));
    }

    public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => new(Descriptor);

    public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => new(new ModelRef("scripted", "main", "test"));

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;
}

/// <summary>A reranker that answers from a function of the query and the documents, and records each call.</summary>
internal sealed class FakeReranker(Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<double>>> score) : IReranker
{
    public List<IReadOnlyList<string>> Batches { get; } = [];

    public static FakeReranker Fixed(params double[] scores) => new((_, documents, _) => Task.FromResult<IReadOnlyList<double>>([.. documents.Select((_, index) => scores[index])]));

    public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
    {
        lock (Batches)
        {
            Batches.Add(documents);
        }

        var scores = await score(query, documents, cancellationToken);
        return [.. scores.Select((value, index) => new RerankScore(index, value))];
    }
}

/// <summary>A retrieval service that answers every request with the chunks it is given, and records the requests.</summary>
internal sealed class FakeRetrieval(params RankedChunk[] chunks) : IRetrievalService
{
    private static int _chunks;

    public List<RetrievalRequest> Requests { get; } = [];

    public Error? Failure { get; init; }

    public static RankedChunk Chunk(string text, string document = "Handbook", int page = 1, double relevance = 0.9) =>
        new($"chunk{System.Threading.Interlocked.Increment(ref _chunks)}", "text", text, null, DocumentId.New(), document, DatasetId.New(), [page], null, null, [], null, null, relevance, 0.5, 0.5, 0);

    public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Failure is { } failure ? Result.Failure<RetrievalResponse>(failure) : Result.Success(new RetrievalResponse(chunks, [], chunks.Length, null)));
    }

    public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
}

/// <summary>A citation service that cites the whole answer to the first source, and records the sources it was given.</summary>
internal sealed class FakeCitations : ICitationService
{
    public List<IReadOnlyList<SuppliedSource>> Given { get; } = [];

    public Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken)
    {
        Given.Add(sources);
        var first = sources[0];
        return Task.FromResult(new CitedAnswer(answer, [new CitationSpan(0, answer.Length, [first.Id])], [new SourceRef(first.Id, first.Kind, first.ChunkId, first.Document, first.DocumentName, first.Dataset, first.Pages, null, first.Score, null, first.Text)]));
    }

    public string RenderInline(CitedAnswer answer) => answer.Text;
}

/// <summary>A tool source that hands out the tools a test gives it, and records the requests.</summary>
internal sealed class FakeTools(params AITool[] tools) : IAgentToolSource
{
    public List<AgentToolRequest> Requests { get; } = [];

    public ValueTask<IReadOnlyList<AITool>> CreateAsync(AgentToolRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return new(tools);
    }
}

/// <summary>The services the model nodes read, built for one test.</summary>
internal static class ModelServices
{
    public static ServiceProvider Build(FakeModels models, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPlatformModelResolver>(models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
        services.AddSingleton<AgentFactory>();
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
}
