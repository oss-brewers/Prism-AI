using System.Net;
using System.Text.Json;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Evaluation;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Tests;

/// <summary>The metrics of an evaluation (design document 06, section 18), worked by hand.</summary>
[Trait("Category", "Unit")]
public sealed class EvaluationScoringTests
{
    private static readonly DatasetId _dataset = DatasetId.New();

    private static RankedChunk Chunk(string id, string text, DocumentId? document = null) =>
        new(id, "text", text, null, document ?? DocumentId.New(), "doc", _dataset, [], null, null, [], null, null, 1, 0, 0, 0);

    [Fact]
    public void A_case__scores_its_rank__recall_and_ndcg__from_documents_and_passages()
    {
        var expected = DocumentId.New();
        var results = new[] { Chunk("a", "Nothing relevant here."), Chunk("b", "The annual LEAVE is 25 days, as agreed."), Chunk("c", "More", expected), Chunk("d", "Other") };

        var score = EvaluationScoring.Score(3, new EvaluationCase("How long?", [expected, DocumentId.New()], ["Annual leave is 25 days"]), results, 3);

        score.Case.Should().Be(3);
        score.Rank.Should().Be(2);
        score.ReciprocalRank.Should().Be(0.5);
        score.Recall.Should().BeApproximately(2.0 / 3, 1e-6, "two of the three expected items are in the first three");
        var gain = (1 / Math.Log2(3)) + (1 / Math.Log2(4));
        var ideal = 1 + (1 / Math.Log2(3)) + (1 / Math.Log2(4));
        score.Ndcg.Should().BeApproximately(gain / ideal, 1e-6);
        score.Results.Should().Equal("a", "b", "c");
    }

    [Fact]
    public void A_case_found_nowhere__scores_nothing__and_the_mean_averages_the_cases()
    {
        var missed = EvaluationScoring.Score(0, new EvaluationCase("Q", Passages: ["unrelated words entirely"]), [Chunk("a", "Leave policy")], 10);
        var hit = EvaluationScoring.Score(1, new EvaluationCase("Q", Passages: ["leave policy"]), [Chunk("a", "Leave policy")], 10);

        (missed.Rank, missed.Recall, missed.ReciprocalRank, missed.Ndcg).Should().Be((null, 0, 0, 0));
        EvaluationScoring.Mean([missed, hit], 10).Should().Be(new EvaluationMetrics(10, 0.5, 0.5, 0.5));
        EvaluationScoring.Mean([], 5).Should().Be(new EvaluationMetrics(5, 0, 0, 0));
        EvaluationScoring.Score(0, new EvaluationCase("Q", Passages: ["!!!"]), [Chunk("a", "x")], 5).Recall.Should().Be(0, "a passage without words expects nothing");
    }

    [Fact]
    public void Two_runs__give_each_case_its_rank_delta()
    {
        EvaluationCaseResult Result(int index, int? rank) => new(index, $"Q{index}", rank, 0, 0, 0, []);

        var deltas = EvaluationScoring.Deltas([Result(0, 3), Result(1, 1), Result(2, null)], [Result(0, 1), Result(1, 2), Result(2, 4)]);

        deltas.Select(delta => delta.Delta).Should().Equal(2, -1, null);
        deltas[2].OtherRank.Should().Be(4);
    }

    [Fact]
    public void Words__are_runs_of_letters_and_digits__of_any_case()
    {
        EvaluationScoring.Words("Leave, 25-days; LEAVE").Should().BeEquivalentTo("LEAVE", "25", "DAYS");
        EvaluationScoring.Words(null).Should().BeEmpty();
        EvaluationScoring.Overlap("", "x").Should().Be(0);
    }

    [Fact]
    public void Two_settings__compare_chunk_by_chunk_by_the_best_rank()
    {
        var changes = EvaluationSets.Changes([Chunk("a", "A"), Chunk("b", "B")], [Chunk("b", "B"), Chunk("c", "C")]);

        changes.Select(change => (change.Chunk, change.FirstRank, change.SecondRank, change.Delta)).Should().Equal(("a", 1, null, null), ("b", 2, 1, 1), ("c", null, 2, null));
    }

    [Theory]
    [InlineData("", 1, "name")]
    [InlineData("Set", 0, "cases")]
    [InlineData("Set", 201, "cases")]
    public void A_set_out_of_its_ranges__is_refused(string name, int cases, string field)
    {
        var request = new EvaluationSetRequest(name, [.. Enumerable.Range(0, cases).Select(_ => new EvaluationCase("Q", Passages: ["p"]))]);

        EvaluationSets.Problem(request)!.Errors.Should().ContainKey(field);
        EvaluationSets.Problem(null)!.Errors.Should().ContainKey("name");
        EvaluationSets.Problem(new EvaluationSetRequest("Set", [new EvaluationCase(" ", Passages: ["p"])]))!.Errors.Should().ContainKey("cases[0].question");
        EvaluationSets.Problem(new EvaluationSetRequest("Set", [new EvaluationCase("Q")]))!.Errors.Should().ContainKey("cases[0]");
        EvaluationSets.Problem(new EvaluationSetRequest("Set", [new EvaluationCase("Q", [default])]))!.Errors.Should().ContainKey("cases[0]");
    }
}

/// <summary>Evaluation sets, their runs, history and comparison, saved queries, and settings compared (FR-RET-021, FR-RET-022), through the API.</summary>
[Trait("Category", "Component")]
[Collection(RetrievalDatabaseCollection.Name)]
public sealed class EvaluationSetTests(RetrievalApiHost fixture) : IClassFixture<RetrievalApiHost>
{
    private string Sets => $"api/v1/datasets/{fixture.Dataset}/evaluation-sets";

    private static object Cases => new[]
    {
        new { question = "How long is annual leave?", passages = new[] { "Annual leave is twenty-five days." } },
        new { question = "How is travel booked?", passages = new[] { "Travel is booked through the desk." } },
        new { question = "What is the parking policy?", passages = new[] { "Parking is free on Fridays." } },
    };

    private static object Loose => new { similarityThreshold = 0.0 };

    private async Task<string> SetAsync(Client.PrismRagClient owner)
    {
        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, Sets, new { name = $"Handbook {IdFactory.System.NewGuid():N}", cases = Cases });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task A_run__computes_recall_mrr_and_ndcg__reproducibly()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var set = await SetAsync(owner);

        var (status, first) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose, k = 5 });
        var (_, again) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose, k = 5 });

        status.Should().Be(HttpStatusCode.Created, first.ToString());
        var metrics = first.GetProperty("metrics");
        metrics.GetProperty("k").GetInt32().Should().Be(5);
        var cases = first.GetProperty("cases").EnumerateArray().ToList();
        cases[0].GetProperty("rank").GetInt32().Should().Be(1);
        cases[1].GetProperty("rank").GetInt32().Should().Be(1);
        cases[2].GetProperty("rank").ValueKind.Should().Be(JsonValueKind.Null, "the parking policy is nowhere");
        metrics.GetProperty("recall").GetDouble().Should().BeApproximately(2.0 / 3, 1e-6);
        metrics.GetProperty("mrr").GetDouble().Should().BeApproximately(2.0 / 3, 1e-6);
        metrics.GetProperty("ndcg").GetDouble().Should().BeApproximately(2.0 / 3, 1e-6);
        again.GetProperty("metrics").ToString().Should().Be(metrics.ToString(), "unchanged data and settings measure the same");
    }

    [Fact]
    public async Task A_run_under_a_template__uses_its_strategy__and_answers_with_measures_and_cost_when_asked()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var set = await SetAsync(owner);

        var (status, structured) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose, template = "builtin/structured" });
        var (_, named) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose, strategy = "sql" });
        var (_, plain) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose });

        status.Should().Be(HttpStatusCode.Created, structured.ToString());
        (structured.GetProperty("strategy").GetString(), structured.GetProperty("template").GetString()).Should().Be(("sql", "builtin/structured"));
        named.GetProperty("strategy").GetString().Should().Be("sql");
        plain.GetProperty("strategy").GetString().Should().Be("hybrid");
        plain.GetProperty("cost").GetProperty("cases").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Two_runs__are_compared_with_each_case_s_rank_delta__and_the_history_keeps_both()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var set = await SetAsync(owner);
        var (_, first) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose });
        var (_, second) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = new { similarityThreshold = 0.0, keywordWeight = 0.0 } });
        var firstId = first.GetProperty("id").GetString();
        var secondId = second.GetProperty("id").GetString();

        var (status, comparison) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, $"{Sets}/{set}/comparison?first={firstId}&other={secondId}");
        var (_, history) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, $"{Sets}/{set}/runs");
        var (_, read) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, $"{Sets}/{set}");

        status.Should().Be(HttpStatusCode.OK, comparison.ToString());
        var deltas = comparison.GetProperty("cases").EnumerateArray().ToList();
        deltas.Should().HaveCount(3);
        foreach (var delta in deltas)
        {
            var index = delta.GetProperty("case").GetInt32();
            var before = first.GetProperty("cases")[index].GetProperty("rank");
            var after = second.GetProperty("cases")[index].GetProperty("rank");
            delta.GetProperty("baseRank").ToString().Should().Be(before.ToString());
            delta.GetProperty("otherRank").ToString().Should().Be(after.ToString());
            if (before.ValueKind == JsonValueKind.Number && after.ValueKind == JsonValueKind.Number)
            {
                delta.GetProperty("delta").GetInt32().Should().Be(before.GetInt32() - after.GetInt32());
            }
        }

        history.EnumerateArray().Select(run => run.GetProperty("id").GetString()).Should().Equal(secondId, firstId);
        read.GetProperty("runs").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task A_set__is_listed__replaced__and_deleted_with_its_runs__and_an_unknown_one_is_not_found()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var set = await SetAsync(owner);
        await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{set}/runs", new { settings = Loose });

        var (_, listed) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, Sets);
        var (replacedStatus, replaced) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Put, $"{Sets}/{set}", new { name = "Renamed", cases = new[] { new { question = "Q?", passages = new[] { "p" } } } });
        var (deleted, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Delete, $"{Sets}/{set}");
        var (gone, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, $"{Sets}/{set}/runs");
        var (unknown, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{IdFactory.System.NewGuid()}/runs", new { });
        var (invalid, problem) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, Sets, new { name = "Empty", cases = Array.Empty<object>() });
        var (deep, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, $"{Sets}/{await SetAsync(owner)}/runs", new { k = 51 });

        listed.EnumerateArray().Should().Contain(item => item.GetProperty("id").GetString() == set);
        replacedStatus.Should().Be(HttpStatusCode.OK);
        replaced.GetProperty("name").GetString().Should().Be("Renamed");
        replaced.GetProperty("runs").GetInt32().Should().Be(1);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
        unknown.Should().Be(HttpStatusCode.NotFound);
        invalid.Should().Be(HttpStatusCode.BadRequest);
        problem.ToString().Should().Contain("cases");
        deep.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_query_is_saved_with_its_settings__and_two_settings_compare_chunk_by_chunk()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var queries = $"api/v1/datasets/{fixture.Dataset}/saved-queries";

        var (saved, query) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, queries, new { name = "Leave", question = "How long is annual leave?", settings = new { topN = 4 } });
        var (_, list) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Get, queries);
        var (blank, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, queries, new { name = "", question = "Q" });
        var (removed, _) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Delete, $"{queries}/{query.GetProperty("id").GetString()}");
        var (compared, comparison) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval/comparison",
            new { question = "How long is annual leave?", datasets = new[] { fixture.Dataset }, first = new { similarityThreshold = 0.0 }, second = new { similarityThreshold = 0.0, topN = 1 } });

        saved.Should().Be(HttpStatusCode.Created, query.ToString());
        query.GetProperty("settings").GetProperty("topN").GetInt32().Should().Be(4);
        list.EnumerateArray().Should().Contain(item => item.GetProperty("name").GetString() == "Leave");
        blank.Should().Be(HttpStatusCode.BadRequest);
        removed.Should().Be(HttpStatusCode.NoContent);
        compared.Should().Be(HttpStatusCode.OK, comparison.ToString());
        var chunks = comparison.GetProperty("chunks").EnumerateArray().ToList();
        chunks[0].GetProperty("chunk").GetString().Should().Be("leave");
        chunks[0].GetProperty("delta").GetInt32().Should().Be(0);
        chunks.Should().Contain(chunk => chunk.GetProperty("chunk").GetString() == "travel" && chunk.GetProperty("secondRank").ValueKind == JsonValueKind.Null);
    }
}
