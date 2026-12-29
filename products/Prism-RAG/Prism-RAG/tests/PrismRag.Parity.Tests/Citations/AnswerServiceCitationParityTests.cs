using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Infrastructure.Text;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Parity.Tests.Citations;

/// <summary>
/// (c) through the Retrieval module's answer service (C1.5): every knowledge turn of the recording, its sources given as
/// retrieval's result and its output as the model's stream, gives the recorded final text, spans, cited sources and
/// inline rendering. The agentic turn is an agent's, not the answer service's, and stays with the completion service.
/// </summary>
public sealed class AnswerServiceCitationParityTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly Turn _turn = new();

    public AnswerServiceCitationParityTests()
    {
        var services = new ServiceCollection();
        var corpus = new CorpusModels(FixtureCorpus.Dimensions);
        services.AddSingleton(new AnalyzerRegistry([new StandardTextAnalyzer()]));
        services.AddRetrievalModule(new ConfigurationBuilder().Build());
        services.AddSingleton<IModelResolver>(new ScriptedModels(corpus, _turn));
        services.AddSingleton<IRetrievalService>(new ScriptedRetrieval(_turn));
        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task The_knowledge_turns__through_the_answer_service__are_cited_as_recorded()
    {
        var recorded = JsonNode.Parse(await File.ReadAllTextAsync(ParityFixture.Fixture("parity/citations/turns.json"), TestContext.Current.CancellationToken))!["turns"]!.AsArray();
        var knowledge = recorded.Where(turn => (string)turn!["mode"]! == "knowledge").ToList();
        knowledge.Should().HaveCount(19);

        foreach (var expected in knowledge)
        {
            _turn.Sources = [.. expected!["sources"]!.AsArray().Select(source => ((int)source!["id"]!, (string)source["text"]!))];
            _turn.Output = [.. expected["output"]!.AsArray().Select(piece => (string)piece!)];
            await using var scope = _services.CreateAsyncScope();
            var answers = scope.ServiceProvider.GetRequiredService<IAnswerService>();
            var citations = scope.ServiceProvider.GetRequiredService<ICitationService>();
            var request = new AnswerRequest(new RetrievalRequest("q", [DatasetId.New()])) { Settings = new AnswerSettings { Citations = (bool)expected["citations"]! } };

            CitedAnswer? cited = null;
            var streamed = string.Empty;
            await foreach (var e in answers.AnswerAsync(request, TestContext.Current.CancellationToken))
            {
                (e as AnswerFailed).Should().BeNull((string)expected["turn"]!);
                cited = e is AnswerCitations c ? c.Answer : cited;
                streamed += e is AnswerContentDelta d ? d.Text : string.Empty;
            }

            var name = (string)expected["turn"]!;
            cited.Should().NotBeNull(name);
            cited!.Text.Should().Be((string)expected["text"]!, name);
            cited.Citations.Select(span => $"{span.Start}-{span.End}:{string.Join(',', span.Sources)}")
                .Should().Equal(expected["spans"]!.AsArray().Select(span => $"{(int)span!["start"]!}-{(int)span["end"]!}:{string.Join(',', span["sources"]!.AsArray().Select(id => (int)id!))}"), name);
            cited.Sources.Select(source => $"{source.Id}:{source.ChunkId}")
                .Should().Equal(expected["citedSources"]!.AsArray().Select(source => $"{(int)source!["id"]!}:{(string?)source["chunkId"]}"), name);
            citations.RenderInline(cited).Should().Be((string)expected["inline"]!, name);
            streamed.Should().NotContain("[ID:", name);
        }
    }

    public void Dispose() => _services.Dispose();

    private sealed class Turn
    {
        public IReadOnlyList<(int Id, string Text)> Sources { get; set; } = [];

        public IReadOnlyList<string> Output { get; set; } = [];
    }

    private sealed class ScriptedRetrieval(Turn turn) : IRetrievalService
    {
        public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
        {
            var dataset = DatasetId.New();
            IReadOnlyList<RankedChunk> chunks = [.. turn.Sources.Select(source => new RankedChunk(
                $"chunk-{source.Id}", "chunk", source.Text, null, DocumentId.New(), $"source-{source.Id}.md", dataset, [], null, null, [], null, null, 1, 0, 0, 0))];
            Result<RetrievalResponse> result = new RetrievalResponse(chunks, [], chunks.Count, null) { EmbeddingModel = "hash@main@scripted" };
            return Task.FromResult(result);
        }

        public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }

    private sealed class ScriptedModels(CorpusModels corpus, Turn turn) : IModelResolver
    {
        public ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IChatClient>(new Client(turn.Output));

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) =>
            ((IModelResolver)corpus).EmbeddingAsync(use, target, cancellationToken);

        public ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken = default) =>
            kind == ModelKind.Chat
                ? ValueTask.FromResult(new ModelFacts("scripted@main@scripted", kind, new ModelDescriptor("scripted", ModelCapabilities.Chat, ContextWindow: 8192)))
                : ((IModelResolver)corpus).DescribeAsync(target, kind, cancellationToken);

        private sealed class Client(IReadOnlyList<string> pieces) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                foreach (var piece in pieces)
                {
                    await Task.Yield();
                    yield return new ChatResponseUpdate(ChatRole.Assistant, piece);
                }
            }

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }
}
