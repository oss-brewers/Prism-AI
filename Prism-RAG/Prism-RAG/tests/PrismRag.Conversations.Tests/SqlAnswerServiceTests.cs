using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Conversations.Tests;

/// <summary>The completions host with the translation of a question into SQL scripted too.</summary>
public sealed class SqlHost : CompletionsHost
{
    public SqlHost(PostgresFixture server)
        : base(server) =>
        Script.Features.Add("retrieval.sql");

    /// <summary>The orders of the fixture: three of 2025 and two of 2024.</summary>
    public static IReadOnlyList<DatasetRow> Orders { get; } =
    [
        Row(0, """{"Order": "A-1", "Year": 2025, "Amount": 10.5, "Date": "2025-01-14", "Paid": true}"""),
        Row(1, """{"Order": "A-2", "Year": 2025, "Amount": 20, "Date": "2025-03-02", "Paid": false}"""),
        Row(2, """{"Order": "B-1", "Year": 2024, "Amount": 7.25, "Date": "2024-11-30", "Paid": true}"""),
        Row(3, """{"Order": "A-3", "Year": 2025, "Amount": 4, "Date": "2025-06-21", "Paid": true}"""),
        Row(4, """{"Order": "B-2", "Year": 2024, "Amount": null, "Date": "2024-12-01", "Paid": false}"""),
    ];

    private static DatasetRow Row(int index, string json) =>
        new(index, JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value.Clone(), StringComparer.Ordinal));

    /// <summary>A Table-template dataset of the client's, in the workspace given, with a document whose active generation holds the rows.</summary>
    public async Task<(string Dataset, string Document)> TableAsync(PrismRagClient client, string workspace, IReadOnlyList<DatasetRow> rows)
    {
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = $"Orders {IdFactory.System.NewGuid():N}", embeddingModel = EmbeddingModel, template = "table" });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        var dataset = body.GetProperty("id").GetString()!;
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("Order,Year\nA-1,2025\n"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "files", "orders.csv");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{dataset}/documents", UriKind.Relative)) { Content = form };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var uploaded = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, uploaded);
        var document = JsonDocument.Parse(uploaded).RootElement.EnumerateArray().Single().GetProperty("id").GetString()!;
        await InWorkspaceAsync(workspace, async services =>
        {
            var lifecycle = services.GetRequiredService<IDocumentLifecycle>();
            var id = DocumentId.Parse(document);
            (await lifecycle.BeginGenerationAsync(id, 1, "hash", TestContext.Current.CancellationToken)).Should().BeTrue();
            (await lifecycle.WriteRowsAsync(id, 1, rows, TestContext.Current.CancellationToken)).Should().BeTrue();
            (await lifecycle.ActivateGenerationAsync(id, 1, new DocumentStats(1, rows.Count, rows.Count * 5L), [], TestContext.Current.CancellationToken)).Should().BeTrue();
            return true;
        });
        return (dataset, document);
    }

    /// <summary>Runs work in a workspace, past the API, as the worker would.</summary>
    public async Task<T> InWorkspaceAsync<T>(string workspace, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(workspace));
        return await work(scope.ServiceProvider);
    }
}

/// <summary>
/// SQL question answering (FR-RET-040; design document 06, section 15) over a Table dataset's rows in PostgreSQL: the
/// answer from one checked statement with its rows cited, the fallback to retrieval, and the limits the statement runs under.
/// </summary>
[Trait("Category", "Integration")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class SqlAnswerServiceTests : IClassFixture<SqlHost>, IDisposable
{
    private readonly SqlHost _fixture;

    public SqlAnswerServiceTests(SqlHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Reset();

    // The completion takes its chat client before retrieval runs, so each test queues the answer before the translation.
    [Fact]
    public async Task How_many_orders_in_2025__is_answered_with_the_count_from_the_rows__each_row_cited()
    {
        using var owner = await _fixture.OwnerAsync();
        var (dataset, document) = await _fixture.TableAsync(owner, _fixture.Team, SqlHost.Orders);
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Orders", datasets = new[] { dataset } });
        var answer = _fixture.Answer("There were 3 orders in 2025 [ID:1][ID:2][ID:3].");
        var translation = _fixture.Answer("""{"dataset": 1, "sql": "SELECT count(*) AS orders FROM rows WHERE \"Year\" = 2025", "evidence": "SELECT * FROM rows WHERE \"Year\" = 2025 ORDER BY _row"}""");

        var (status, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How many orders were there in 2025?" });

        status.Should().Be(HttpStatusCode.OK, body);
        translation.Requests.Single().LastUserText.Should().Contain("\"Amount\" numeric").And.Contain("\"Date\" timestamptz").And.Contain("\"Paid\" boolean").And.Contain("\"Order\" text");
        var retrieval = events.Single(item => item.Name == CompletionEvents.RetrievalCompleted).Data;
        var table = retrieval.GetProperty("table");
        table.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).Should().Equal("orders");
        table.GetProperty("rows")[0][0].GetString().Should().Be("3");
        table.GetProperty("statement").GetString().Should().EndWith("LIMIT 200");
        retrieval.GetProperty("supplied").GetInt32().Should().Be(3);
        var given = answer.Requests.Single();
        string.Join("\n", given.Messages.Select(message => message.Text).Append(given.Options?.Instructions)).Should().Contain("<result>").And.Contain("| orders |").And.Contain("| 3 |").And.Contain("Order: A-2");
        var references = events.Single(item => item.Name == CompletionEvents.Citations).Data.GetProperty("references").EnumerateArray().ToList();
        references.Should().HaveCount(3);
        references.Should().OnlyContain(reference => reference.GetProperty("documentName").GetString() == "orders.csv");
        references.Select(reference => reference.GetProperty("chunkId").GetString()).Should().Equal(
            $"{DocumentId.Parse(document).Value:N}:row:0", $"{DocumentId.Parse(document).Value:N}:row:1", $"{DocumentId.Parse(document).Value:N}:row:3");
    }

    [Fact]
    public async Task A_statement_that_keeps_the_rows__cites_them_without_evidence()
    {
        using var owner = await _fixture.OwnerAsync();
        var (dataset, _) = await _fixture.TableAsync(owner, _fixture.Team, SqlHost.Orders);
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Orders", datasets = new[] { dataset } });
        _fixture.Answer("A-2 [ID:1] and A-1 [ID:2].");
        _fixture.Answer("""{"sql": "SELECT _document, _row, \"Order\", \"Amount\" FROM rows WHERE \"Amount\" > 9 ORDER BY \"Amount\" DESC"}""");

        var (_, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "Which orders were over 9?" });

        var table = events.Single(item => item.Name == CompletionEvents.RetrievalCompleted).Data.GetProperty("table");
        table.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).Should().Equal("Order", "Amount");
        table.GetProperty("rows").EnumerateArray().Select(row => row[0].GetString()).Should().Equal("A-2", "A-1");
        events.Single(item => item.Name == CompletionEvents.Citations).Data.GetProperty("references").GetArrayLength().Should().Be(2, body);
    }

    [Fact]
    public async Task An_invalid_translation__falls_back_to_retrieval__with_the_reason_in_the_trace()
    {
        using var owner = await _fixture.OwnerAsync();
        var (dataset, _) = await _fixture.TableAsync(owner, _fixture.Team, SqlHost.Orders);
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Orders", datasets = new[] { dataset } });
        _fixture.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Order A-1 was placed in January 2025.")];
        _fixture.Answer("Order A-1 was placed in January [ID:1].");
        _fixture.Answer("""{"sql": "DELETE FROM documents"}""");

        var (status, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "When was order A-1 placed?" });

        status.Should().Be(HttpStatusCode.OK, body);
        var retrieval = events.Single(item => item.Name == CompletionEvents.RetrievalCompleted).Data;
        retrieval.TryGetProperty("table", out var table).Should().BeFalse(table.ToString());
        retrieval.GetProperty("note").GetString().Should().Contain("refused").And.Contain("SELECT");
        events.Single(item => item.Name == CompletionEvents.Citations).Data.GetProperty("references").EnumerateArray().Single().GetProperty("chunkId").GetString().Should().Be("c1");
    }

    [Fact]
    public async Task A_model_that_gives_no_statement__falls_back_too()
    {
        using var owner = await _fixture.OwnerAsync();
        var (dataset, _) = await _fixture.TableAsync(owner, _fixture.Team, SqlHost.Orders);
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Orders", datasets = new[] { dataset } });
        _fixture.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Orders ship weekly.")];
        _fixture.Answer("Orders ship weekly [ID:1].");
        _fixture.Answer("I cannot write SQL for that.");

        var (_, _, events, _) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How often do orders ship?" });

        events.Single(item => item.Name == CompletionEvents.RetrievalCompleted).Data.GetProperty("note").GetString().Should().Contain("no statement");
    }

    [Fact]
    public async Task Row_level_security__hides_another_workspace_s_rows__and_the_statement_can_neither_write_nor_run_on()
    {
        using var owner = await _fixture.OwnerAsync();
        var (ours, _) = await _fixture.TableAsync(owner, _fixture.Team, SqlHost.Orders);
        var other = (await owner.V1.Workspaces.PostAsync(new PrismRag.Client.Generated.Models.CreateWorkspaceRequest { Name = $"Other {IdFactory.System.NewGuid():N}" }, cancellationToken: Cancellation))!.Id!;
        using var elsewhere = await _fixture.SignedInAsync(ConversationsHost.Email, other);
        (await ConversationsHost.SendAsync(elsewhere, HttpMethod.Post, "api/v1/provider-instances", new { providerId = PrismRag.Testing.Models.ScriptedModelProvider.ProviderId, name = "main", apiKey = PrismRag.Testing.Models.ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        var (theirs, _) = await _fixture.TableAsync(elsewhere, other, SqlHost.Orders);

        var (count, columns, own, written, slow) = await _fixture.InWorkspaceAsync(_fixture.Team, async services =>
        {
            var rows = services.GetRequiredService<IDatasetRowQueries>();
            var timeout = TimeSpan.FromSeconds(5);
            return (
                await rows.QueryAsync(DatasetId.Parse(theirs), "SELECT count(*) AS n FROM rows", timeout, Cancellation),
                await rows.ColumnsAsync(DatasetId.Parse(theirs), Cancellation),
                await rows.QueryAsync(DatasetId.Parse(ours), "SELECT count(*) AS n FROM rows", timeout, Cancellation),
                await rows.QueryAsync(DatasetId.Parse(ours), "DELETE FROM documents RETURNING 1", timeout, Cancellation),
                await rows.QueryAsync(DatasetId.Parse(ours), "SELECT pg_sleep(3) FROM rows", TimeSpan.FromMilliseconds(200), Cancellation));
        });

        count.Value.Rows.Single().Single().Should().Be("0", "the other workspace's rows are not this one's to read");
        columns.Should().BeEmpty();
        own.Value.Rows.Single().Single().Should().Be("5");
        written.IsFailure.Should().BeTrue("the statement runs in a read-only transaction");
        written.Error.Code.Should().Be("rows.query_failed");
        slow.IsFailure.Should().BeTrue("the statement stops at its timeout");
        (await _fixture.InWorkspaceAsync(_fixture.Team, services => services.GetRequiredService<IDatasetRowQueries>().QueryAsync(DatasetId.Parse(ours), "SELECT count(*) AS n FROM rows", TimeSpan.FromSeconds(5), Cancellation)))
            .Value.Rows.Single().Single().Should().Be("5", "the refused statements changed nothing");
    }
}
