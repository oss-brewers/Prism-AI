using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using PrismRag.Api.ExternalRetrieval;
using PrismRag.Api.Tests.Mcp;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Api.Tests;

/// <summary>
/// The external retrieval API (WP-8.9, FR-API-012): the knowledge-retrieval contract third-party platforms call, its
/// request and response shapes, top-k and score threshold, metadata conditions, and errors in the contract's shape.
/// </summary>
[Trait("Category", "Component")]
public sealed class ExternalRetrievalTests(McpHost host) : IClassFixture<McpHost>
{
    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string? key, object body, string path = "api/v1/external/retrieval")
    {
        using var http = host.Host.App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Host.Address, path)) { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task A_query__answers_scored_records_with_their_titles_and_metadata__top_k_at_most()
    {
        var key = await host.KeyAsync(host.First, "datasets:read");

        var (status, body) = await PostAsync(key, new { knowledge_id = host.First.Dataset, query = "How many days of annual leave?", retrieval_setting = new { top_k = 2, score_threshold = 0.0 } });

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        var records = body.GetProperty("records");
        records.GetArrayLength().Should().BeInRange(1, 2);
        var best = records[0];
        (best.GetProperty("content").GetString(), best.GetProperty("title").GetString()).Should().Be(("Annual leave is twenty-five days.", host.First.DocumentName));
        best.GetProperty("score").GetDouble().Should().BeInRange(0, 1);
        (best.GetProperty("metadata").GetProperty("document_id").GetString(), best.GetProperty("metadata").GetProperty("dataset_id").GetString()).Should().Be((host.First.Document, host.First.Dataset));
        records.EnumerateArray().Select(record => record.GetProperty("score").GetDouble()).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task The_score_threshold__leaves_out_the_records_below_it__and_metadata_conditions_are_read_or_refused()
    {
        var key = await host.KeyAsync(host.First, "datasets:read");

        var (_, strict) = await PostAsync(key, new { knowledge_id = host.First.Dataset, query = "annual leave", retrieval_setting = new { top_k = 5, score_threshold = 1.0 } });
        var (badStatus, bad) = await PostAsync(key, new { knowledge_id = host.First.Dataset, query = "annual leave", metadata_condition = new { logical_operator = "and", conditions = new[] { new { name = new[] { "year" }, comparison_operator = "between", value = "2020" } } } });
        var filter = ExternalRetrievalEndpoints.Filter(new ExternalMetadataCondition("or", [new ExternalCondition(["team", "group"], "start with", JsonSerializer.SerializeToElement("sales")), new ExternalCondition(["year"], "empty", null)]));

        strict.GetProperty("records").EnumerateArray().Should().OnlyContain(record => record.GetProperty("score").GetDouble() >= 1.0);
        (badStatus, bad.GetProperty("error_code").GetInt32()).Should().Be((HttpStatusCode.BadRequest, ExternalRetrievalEndpoints.InvalidRequest));
        filter.Value!.Logic.Should().Be("or");
        filter.Value.Conditions!.Select(condition => (condition.Key, condition.Operator)).Should().Equal(("team", "starts with"), ("group", "starts with"), ("year", "is empty"));
        ExternalRetrievalEndpoints.Filter(null).Value.Should().BeNull();
    }

    [Fact]
    public async Task Errors__are_answered_in_the_contract_s_shape()
    {
        var key = await host.KeyAsync(host.First, "datasets:read");
        var chatOnly = await host.KeyAsync(host.First, "chat:use");

        var (unknownStatus, unknown) = await PostAsync(key, new { knowledge_id = DatasetId.New().ToString(), query = "leave" });
        var (otherStatus, other) = await PostAsync(key, new { knowledge_id = host.Second.Dataset, query = "leave" });
        var (scopeStatus, scope) = await PostAsync(chatOnly, new { knowledge_id = host.First.Dataset, query = "leave" });
        var (emptyStatus, empty) = await PostAsync(key, new { knowledge_id = host.First.Dataset, query = " " });
        var (anonymousStatus, _) = await PostAsync(null, new { knowledge_id = host.First.Dataset, query = "leave" });

        (unknownStatus, unknown.GetProperty("error_code").GetInt32()).Should().Be((HttpStatusCode.NotFound, ExternalRetrievalEndpoints.KnowledgeNotFound));
        (otherStatus, other.GetProperty("error_code").GetInt32()).Should().Be((HttpStatusCode.NotFound, ExternalRetrievalEndpoints.KnowledgeNotFound));
        (scopeStatus, scope.GetProperty("error_code").GetInt32()).Should().Be((HttpStatusCode.Forbidden, ExternalRetrievalEndpoints.AuthorizationFailed));
        scope.GetProperty("error_msg").GetString().Should().NotBeNullOrEmpty();
        (emptyStatus, empty.GetProperty("error_code").GetInt32()).Should().Be((HttpStatusCode.BadRequest, ExternalRetrievalEndpoints.InvalidRequest));
        anonymousStatus.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_health_probe__answers_a_key_that_may_retrieve()
    {
        using var http = host.Host.App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Host.Address, "api/v1/external/retrieval/health"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await host.KeyAsync(host.First, "datasets:read"));

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
