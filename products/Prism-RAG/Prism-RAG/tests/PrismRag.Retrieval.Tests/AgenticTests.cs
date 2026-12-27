using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Conformance;
using PrismRag.Plugins.Strategies;
using PrismRag.Retrieval.Answers;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>Agentic retrieval through the host (C5.7, <c>AgenticStrategyTests</c>; L08, section 6).</summary>
[Trait("Category", "Unit")]
public sealed class AgenticStrategyTests
{
    private static readonly DatasetId _dataset = DatasetId.New();

    private static RankedChunk Read(string id) =>
        new(id, "text", $"Text of {id}.", null, DocumentId.New(), "Handbook", _dataset, [1], null, null, [], null, null, 0.8, 0, 0, 0);

    private sealed class Services(IAgenticRetriever? retriever) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IAgenticRetriever) ? retriever : null;
    }

    private sealed class NoPipeline : IRetrievalPipeline
    {
        public Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("The agentic strategy runs no pipeline of its own.");
    }

    private sealed class NoModels : IStrategyModels
    {
        public ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException("The agentic strategy calls no model of its own.");
    }

    private static readonly DateTimeOffset _deadline = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static StrategyContext Context(IAgenticRetriever? retriever, object? settings = null) => new()
    {
        Request = new ResolvedRetrieval(new RetrievalRequest("Who approves leave?", [_dataset]) { History = [new RetrievalTurn("user", "Hello")] }, AgenticStrategy.Id, RetrievalSettings.Default, [_dataset]),
        Principal = new KnowledgePrincipal(WorkspaceId.New(), "dana", PrincipalKind.User),
        Settings = JsonSerializer.SerializeToElement(settings ?? new { }),
        Deadline = _deadline,
        Budget = new StrategyBudget(8, 50_000),
        Pipeline = new NoPipeline(),
        Models = new NoModels(),
        Services = new Services(retriever),
    };

    [Fact]
    public async Task Without_a_retriever__it_is_unavailable__with_the_reason()
    {
        var result = await new AgenticStrategy().RetrieveAsync(Context(null), TestContext.Current.CancellationToken);

        result.Error.Code.Should().Be(StrategyErrorCodes.Unavailable);
        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Message.Should().Contain("agentic retriever");
    }

    [Fact]
    public async Task With_a_retriever__its_passages_and_answer_are_returned__and_the_scope__effort__deadline_and_history_reach_it()
    {
        var retriever = new ScriptedAgenticRetriever([Read("policy"), Read("approval")], "Managers approve leave [ID:2].") { Completeness = Completeness.StoppedAt("tool-calls") };
        var context = Context(retriever, new { effort = "high", answer = true, webSearch = true });

        var response = (await new AgenticStrategy().RetrieveAsync(context, TestContext.Current.CancellationToken)).Value;

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("policy", "approval");
        response.Answer.Should().Be("Managers approve leave [ID:2].");
        response.Completeness.Should().Be(Completeness.StoppedAt("tool-calls"));
        var request = retriever.Requests.Should().ContainSingle().Subject;
        (request.Effort, request.Deadline, request.WantAnswer, request.AllowWebSearch).Should().Be(("high", _deadline, true, true));
        request.Datasets.Should().Equal(_dataset);
        request.History.Should().ContainSingle();
        request.Principal.Subject.Should().Be("dana");
    }

    [Fact]
    public async Task An_unknown_effort_level__is_read_as_medium__and_no_answer_is_asked_for_unless_the_settings_say_so()
    {
        var retriever = new ScriptedAgenticRetriever([Read("policy")], "An answer.");

        var response = (await new AgenticStrategy().RetrieveAsync(Context(retriever, new { effort = "extreme" }), TestContext.Current.CancellationToken)).Value;

        retriever.Requests.Single().Effort.Should().Be("medium");
        response.Answer.Should().BeNull();
    }

    [Fact]
    public async Task A_retriever_s_failure__is_the_strategy_s()
    {
        var retriever = new ScriptedAgenticRetriever([], error: Error.DependencyFailed("agent.failed", "The agent failed."));

        var result = await new AgenticStrategy().RetrieveAsync(Context(retriever), TestContext.Current.CancellationToken);

        result.Error.Code.Should().Be("agent.failed");
    }

}

/// <summary>An answer a host's agentic retriever gave (C5.7): kept, with only its markers checked.</summary>
[Trait("Category", "Unit")]
public sealed class AgenticAnswerTests
{
    private sealed class Retrieval : IRetrievalService
    {
        public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success(new RetrievalResponse(
                [new RankedChunk("c1", "text", "Annual leave is twenty-five days a year.", null, DocumentId.New(), "Handbook", DatasetId.New(), [1], null, null, [], null, null, 0.9, 0, 0, 0)], [], 1, null)
            { Strategy = AgenticStrategy.Id, Answer = "Leave is twenty-five days [ID:1]." }));

        public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }

    private sealed class Citations : ICitationService
    {
        public List<CitationOptions> Options { get; } = [];

        public Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken)
        {
            Options.Add(options);
            return Task.FromResult(new CitedAnswer(answer.Replace(" [ID:1]", string.Empty, StringComparison.Ordinal), [new CitationSpan(0, answer.IndexOf(" [ID:1]", StringComparison.Ordinal), [1])], []));
        }

        public string RenderInline(CitedAnswer answer) => answer.Text;
    }

    private sealed class NoModels : IModelResolver
    {
        public ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException("No model is called for a host's answer.");

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken) => throw new InvalidOperationException("No model is described for a host's answer.");
    }

    [Fact]
    public async Task The_host_s_answer_stands__without_a_model_call__and_only_its_markers_are_attributed()
    {
        var citations = new Citations();
        var service = new AnswerService(new Retrieval(), new NoModels(), citations);
        var events = new List<AnswerEvent>();
        await foreach (var item in service.AnswerAsync(new AnswerRequest(new RetrievalRequest("How long is leave?", [DatasetId.New()])), TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }

        events.Should().NotContain(item => item is AnswerFailed);
        var completed = events.OfType<AnswerCompleted>().Single();
        completed.Text.Should().Be("Leave is twenty-five days.");
        completed.Citations.Should().ContainSingle();
        citations.Options.Should().ContainSingle().Which.Similarity.Should().BeFalse();
        events.OfType<AnswerRetrievalCompleted>().Single().Strategy.Should().Be(AgenticStrategy.Id);
    }
}
