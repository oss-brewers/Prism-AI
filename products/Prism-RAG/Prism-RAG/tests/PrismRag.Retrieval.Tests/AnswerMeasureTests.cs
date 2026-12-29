using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Evaluation;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>The answer measures of an evaluation run (C5.9, <c>AnswerMeasureTests</c>; RAG-EVL-2).</summary>
[Trait("Category", "Unit")]
public sealed class AnswerMeasureTests
{
    private static SourceRef Source(int id, string text) => new(id, "text", $"c{id}", DocumentId.New(), "Handbook", DatasetId.New(), [1], null, 0.9, null, text);

    private static readonly IReadOnlyList<SourceRef> _sources = [Source(1, "Annual leave is twenty-five days a year."), Source(2, "Travel is booked through the travel desk.")];

    // "Annual leave is twenty-five days." cites 1, correctly; "Travel is booked by email or phone." cites 2, which does not support it.
    private static MeasuredAnswer Answer()
    {
        const string text = "Annual leave is twenty-five days. Travel is booked by email or phone.";
        return new MeasuredAnswer(text, [new CitationSpan(0, 33, [1]), new CitationSpan(34, text.Length, [2])], _sources, Empty: false);
    }

    [Fact]
    public async Task Lexically__groundedness__citation_precision__coverage_and_statements_are_measured()
    {
        var item = new EvaluationCase("How long is leave?") { Answer = "Twenty-five days.", Statements = ["Annual leave is twenty-five days", "Leave carries over"] };

        var measures = await new AnswerMeasurer(null).MeasureAsync(item, Answer(), TestContext.Current.CancellationToken);

        measures.Grader.Should().Be(AnswerMeasurer.Lexical);
        measures.CitationCoverage.Should().Be(1);
        measures.Groundedness.Should().Be(0.5, "the passages hold the first sentence's words, not the second's");
        measures.CitationPrecision.Should().Be(0.5);
        measures.Statements.Should().Be(0.5);
        measures.Unanswerable.Should().BeNull();
    }

    [Fact]
    public async Task An_unanswerable_question__is_measured_by_whether_it_was_declined()
    {
        var item = new EvaluationCase("What is the canteen menu?") { Answer = string.Empty };

        var declined = await new AnswerMeasurer(null).MeasureAsync(item, new MeasuredAnswer("Nothing was found.", [], [], Empty: true), TestContext.Current.CancellationToken);
        var refused = await new AnswerMeasurer(null).MeasureAsync(item, new MeasuredAnswer("I don't know.", [], [], Empty: false), TestContext.Current.CancellationToken);
        var invented = await new AnswerMeasurer(null).MeasureAsync(item, new MeasuredAnswer("Soup on Mondays.", [], [], Empty: false), TestContext.Current.CancellationToken);

        (declined.Unanswerable, refused.Unanswerable, invented.Unanswerable).Should().Be((1d, 1d, 0d));
        declined.Groundedness.Should().BeNull();
    }

    [Fact]
    public async Task A_grader_model__judges_support__and_an_unusable_answer_falls_back_to_the_lexical_grader()
    {
        var item = new EvaluationCase("How long is leave?") { Statements = ["Annual leave is twenty-five days"] };
        var graded = new AnswerMeasurer(new Grader("""{"supported":[1,2],"citations":[1],"statements":[1]}"""));
        var broken = new AnswerMeasurer(new Grader("not json"));

        var measures = await graded.MeasureAsync(item, Answer(), TestContext.Current.CancellationToken);
        var fallback = await broken.MeasureAsync(item, Answer(), TestContext.Current.CancellationToken);

        measures.Grader.Should().Be(ModelFeatures.EvaluationGrade);
        (measures.Groundedness, measures.CitationPrecision, measures.Statements).Should().Be((1d, 0.5, 1d));
        graded.Tokens.Should().Be(30);
        fallback.Grader.Should().Be(AnswerMeasurer.Lexical);
        fallback.Groundedness.Should().Be(0.5);
    }

    [Fact]
    public void The_run_s_measures__are_the_mean_over_the_cases_each_applies_to()
    {
        var mean = AnswerMeasurer.Mean([new AnswerMeasures(1, 0.5, 1, null, null, "lexical"), new AnswerMeasures(0.5, null, 0, null, 1, "lexical"), new AnswerMeasures(null, null, null, 0, null, "lexical")], "lexical")!;

        (mean.Groundedness, mean.CitationPrecision, mean.CitationCoverage, mean.Unanswerable, mean.Statements).Should().Be((0.75, 0.5, 0.5, 0d, 1d));
        AnswerMeasurer.Mean([], "lexical").Should().BeNull();
    }

    private sealed class Grader(string answer) : IModelResolver
    {
        public ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken = default)
        {
            use.Feature.Should().Be(ModelFeatures.EvaluationGrade);
            return ValueTask.FromResult<IChatClient>(new Client(answer));
        }

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private sealed class Client(string answer) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)) { Usage = new UsageDetails { InputTokenCount = 20, OutputTokenCount = 10 } });

            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }
}
