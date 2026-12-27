using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Sql;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Tests;

/// <summary>The rows of a test: their columns, and the result of each statement by a part of its text.</summary>
internal sealed class FakeRows : IDatasetRowQueries
{
    public List<RowColumn> Columns { get; } = [new("Order", "text", ["A-1"]), new("Amount", "numeric", ["10.5"])];

    public List<(string Contains, Result<RowQueryResult> Result)> Results { get; } = [];

    public List<string> Statements { get; } = [];

    public Task<IReadOnlyList<RowColumn>> ColumnsAsync(DatasetId dataset, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RowColumn>>(Columns);

    public Task<Result<RowQueryResult>> QueryAsync(DatasetId dataset, string statement, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Statements.Add(statement);
        return Task.FromResult(Results.First(entry => statement.Contains(entry.Contains, StringComparison.Ordinal)).Result);
    }
}

/// <summary>SQL question answering (FR-RET-040) with the rows and the model scripted: when it applies, and each reason it falls back.</summary>
[Trait("Category", "Unit")]
public sealed class SqlAnswerUnitTests : IDisposable
{
    private readonly FakeRows _rows = new();

    private readonly RetrievalHarness _harness;

    public SqlAnswerUnitTests()
    {
        _harness = new RetrievalHarness(configure: services => services.AddLogging().AddSingleton<IDatasetRowQueries>(_rows));
        _harness.Catalog.Datasets[_harness.Dataset] = _harness.Catalog.Datasets[_harness.Dataset] with { Template = "table" };
    }

    public void Dispose() => _harness.Dispose();

    private static RowQueryResult Count(string value) => new(["n"], [[value]], [null]);

    private async Task<SqlOutcome> AnswerAsync(string answer, string question = "How many orders?", IReadOnlyList<DatasetId>? datasets = null)
    {
        _harness.Models.Chat = new PromptChatClient(_ => answer);
        await using var scope = _harness.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISqlAnswerService>().AnswerAsync(question, datasets ?? [_harness.Dataset], RetrievalSettings.Default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task An_aggregate__cites_the_rows_of_its_evidence__named_by_their_documents()
    {
        var document = DocumentId.New();
        _harness.Catalog.Names[document] = "orders.csv";
        _rows.Results.Add(("count(*)", Count("2")));
        _rows.Results.Add(("SELECT *", new RowQueryResult(["Order", "Amount"], [["A-1", "10.5"], ["A-2", null]], [new RowSource(document, 0), new RowSource(document, 4)])));

        var outcome = await AnswerAsync("""{"sql": "SELECT count(*) AS n FROM rows", "evidence": "SELECT * FROM rows"}""");

        outcome.Fallback.Should().BeNull();
        var answer = outcome.Answer!;
        answer.Table.Rows.Single().Should().Equal("2");
        answer.Rows.Select(row => (row.Id, row.Text, row.DocumentName, row.HeadingPath[0])).Should().Equal(
            ($"{document.Value:N}:row:0", "Order: A-1; Amount: 10.5", "orders.csv", "Row 1"),
            ($"{document.Value:N}:row:4", "Order: A-2; Amount: null", "orders.csv", "Row 5"));
        _rows.Statements.Should().Equal("SELECT * FROM (SELECT count(*) AS n FROM rows) AS answer LIMIT 200", "SELECT * FROM (SELECT * FROM rows) AS answer LIMIT 20");
    }

    [Fact]
    public async Task Evidence_that_is_refused_or_fails__leaves_the_answer_uncited()
    {
        _rows.Results.Add(("count(*)", Count("2")));
        _rows.Results.Add(("SELECT *", Error.Unprocessable("rows.query_failed", "no")));

        var refused = await AnswerAsync("""{"sql": "SELECT count(*) AS n FROM rows", "evidence": "SELECT * FROM documents"}""", "first");
        var failed = await AnswerAsync("""{"sql": "SELECT count(*) AS n FROM rows", "evidence": "SELECT * FROM rows"}""", "second");

        refused.Answer!.Rows.Should().BeEmpty();
        failed.Answer!.Rows.Should().BeEmpty();
        failed.Answer.Table.Columns.Should().Equal("n");
    }

    [Fact]
    public async Task Without_a_table_dataset__or_a_question__sql_answering_does_not_apply()
    {
        var general = DatasetId.New();
        _harness.Catalog.Datasets[general] = _harness.Catalog.Datasets[_harness.Dataset] with { Id = general, Template = "general" };

        (await AnswerAsync("{}", datasets: [general])).Should().Be(SqlOutcome.NotApplicable);
        (await AnswerAsync("{}", datasets: [])).Should().Be(SqlOutcome.NotApplicable);
        (await AnswerAsync("{}", question: " ")).Should().Be(SqlOutcome.NotApplicable);
    }

    [Theory]
    [InlineData("""{"sql": "DELETE FROM rows"}""", "refused")]
    [InlineData("""{"sql": "  "}""", "no statement")]
    [InlineData("""{"query": "SELECT 1"}""", "no statement")]
    [InlineData("""{"dataset": 2, "sql": "SELECT 1 FROM rows"}""", "no statement")]
    [InlineData("""{"dataset": 0, "sql": "SELECT 1 FROM rows"}""", "no statement")]
    [InlineData("not json", "no statement")]
    public async Task A_translation_that_cannot_run__falls_back_with_the_reason(string answer, string reason)
    {
        var outcome = await AnswerAsync(answer, $"question {reason} {answer.Length}");

        outcome.Answer.Should().BeNull();
        outcome.Fallback.Should().Contain(reason);
        _rows.Statements.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_run__no_rows__and_no_model__fall_back_with_the_reason()
    {
        _rows.Results.Add(("SELECT", Error.Unprocessable("rows.query_failed", "The statement over the rows failed: boom")));
        var failed = await AnswerAsync("""{"sql": "SELECT 1 FROM rows"}""", "failed run");

        _harness.Models.Chat = null;
        await using var scope = _harness.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlAnswerService>();
        var noModel = await service.AnswerAsync("no model", [_harness.Dataset], RetrievalSettings.Default, TestContext.Current.CancellationToken);
        _rows.Columns.Clear();
        var empty = await service.AnswerAsync("no rows", [_harness.Dataset], RetrievalSettings.Default, TestContext.Current.CancellationToken);

        failed.Fallback.Should().Contain("boom");
        noModel.Fallback.Should().Contain("could not be translated");
        empty.Fallback.Should().Contain("no rows yet");
    }

    [Fact]
    public void The_prompt__describes_each_dataset_s_columns__with_samples_cut_short()
    {
        var dataset = new SearchableDataset(DatasetId.New(), WorkspaceId.New(), "Orders", "en", RetrievalHarness.Model, RetrievalHarness.Dimensions, 0);

        var prompt = SqlAnswerService.Prompt("How many?", [(dataset, [new RowColumn("Note", "text", [new string('n', 80)]), new RowColumn("Empty", "text", [])])]);

        prompt.Should().Contain("Dataset 1: Orders").And.Contain($"- \"Note\" text (for example {new string('n', 60)})").And.Contain("- \"Empty\" text\n").And.EndWith("Question: How many?");
        SqlAnswerService.RowText(["a", "b"], ["1"]).Should().Be("a: 1; b: null");
        SqlAnswerService.Translation(JsonElement.Parse("""{"sql": "SELECT 1", "evidence": 3}"""), 1).Should().Be(((int, string, string?))(0, "SELECT 1", null));
        SqlAnswerService.Translation(null, 1).Should().BeNull();
    }
}
