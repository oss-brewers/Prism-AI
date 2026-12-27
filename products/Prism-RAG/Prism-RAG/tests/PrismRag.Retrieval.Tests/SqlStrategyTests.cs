using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Sql;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>SQL as a strategy (C5.8, <c>SqlStrategyTests</c>; L08, section 6).</summary>
[Trait("Category", "Unit")]
public sealed class SqlStrategyTests
{
    private static readonly DatasetId _dataset = DatasetId.New();

    private static RankedChunk Row(string id) => new(id, "record", $"Row {id}.", null, DocumentId.New(), "Sales.csv", _dataset, [], null, null, [], null, null, 1, 0, 0, 0);

    private sealed class Sql(SqlOutcome outcome) : ISqlAnswerService
    {
        public Task<SqlOutcome> AnswerAsync(string question, IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(outcome);
    }

    private sealed class Services(ISqlAnswerService? sql) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ISqlAnswerService) ? sql : null;
    }

    private sealed class Pipeline : IRetrievalPipeline
    {
        public int Runs { get; private set; }

        public Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(Result.Success(new PipelineResult([Row("hybrid")], [], 1) { Query = request.Question }));
        }
    }

    private sealed class NoModels : IStrategyModels
    {
        public ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static StrategyContext Context(ISqlAnswerService? sql, Pipeline pipeline) => new()
    {
        Request = new ResolvedRetrieval(new RetrievalRequest("What were sales in March?", [_dataset]), SqlStrategy.Id, RetrievalSettings.Default, [_dataset]),
        Principal = new KnowledgePrincipal(WorkspaceId.New(), "dana", PrincipalKind.User),
        Settings = JsonElement.Parse("{}"),
        Deadline = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
        Budget = new StrategyBudget(8, 50_000),
        Pipeline = pipeline,
        Models = new NoModels(),
        Services = new Services(sql),
    };

    [Fact]
    public async Task An_answer__is_the_result_as_a_table__then_the_rows_it_rests_on__without_a_pipeline_run()
    {
        var table = new SqlTable("SELECT month, total FROM rows WHERE month = 'March' LIMIT 200", ["month", "total"], [["March", "1|200"]]);
        var pipeline = new Pipeline();
        var context = Context(new Sql(new SqlOutcome(new SqlAnswer(_dataset, table, [Row("r1"), Row("r2")]), null)), pipeline);

        var response = (await new SqlStrategy().RetrieveAsync(context, TestContext.Current.CancellationToken)).Value;

        pipeline.Runs.Should().Be(0);
        response.Chunks.Select(chunk => chunk.Id).Skip(1).Should().Equal("r1", "r2");
        response.Chunks[0].Kind.Should().Be("table");
        response.Chunks[0].Via.Should().Be("sql");
        response.Chunks[0].Text.Should().Be("| month | total |\n|---|---|\n| March | 1\\|200 |");
        response.Documents.Should().HaveCount(2);
        context.Trace.Single().Notes[0].Should().Contain("SELECT month");
    }

    [Fact]
    public async Task A_failure__runs_hybrid_and_notes_why__and_no_table_dataset__is_partial_at_requirements()
    {
        var failed = Context(new Sql(new SqlOutcome(null, "The statement was refused: it modifies rows.")), new Pipeline());
        var none = Context(new Sql(SqlOutcome.NotApplicable), new Pipeline());

        var afterFailure = (await new SqlStrategy().RetrieveAsync(failed, TestContext.Current.CancellationToken)).Value;
        var withoutTables = (await new SqlStrategy().RetrieveAsync(none, TestContext.Current.CancellationToken)).Value;

        afterFailure.Chunks.Single().Id.Should().Be("hybrid");
        afterFailure.Completeness.Should().Be(Completeness.Complete);
        failed.Trace.Single().Notes[0].Should().Contain("modifies rows");
        withoutTables.Completeness.Should().Be(Completeness.StoppedAt("requirements"));
    }

    [Fact]
    public async Task Sql__keeps_the_rules_of_the_pipeline_as_a_service()
    {
        var faults = await PrismRag.Conformance.StrategyKit.RunAsync(new SqlStrategy(), TestContext.Current.CancellationToken);

        faults.Should().BeEmpty();
    }
}
