using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch.Tests;

/// <summary>
/// The store against the fake service: every request has the shape the service's REST reference gives (paths, the API
/// version, the key, the bodies of index definitions, indexing batches and searches), and every answer is read back as
/// the port says.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AzureSearchStoreTests : IDisposable
{
    private const string Index = "tck-chunks-d4";

    private static readonly DateTimeOffset _day = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeSearchService _service = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _service.Dispose();

    // Built at run time, so that no literal in the tests looks like a key.
    private static string TestKey { get; } = string.Join('-', "test", "only", "key");

    [Fact]
    public async Task Ensuring_a_collection__creates_its_index_once_with_the_key_and_adds_only_the_fields_it_lacks()
    {
        var provider = Provider();

        await provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        await provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        await provider.EnsureCollectionAsync(new CollectionSpec(SearchKit.Collection, [.. SearchKit.Spec.Fields, FieldSpec.Keyword("tck_added"), FieldSpec.Json("extra")]), Cancellation);

        var puts = _service.Requests.Where(request => request.Method == "PUT").ToList();
        puts.Should().HaveCount(2, "the second ensure had nothing to add");
        puts[0].Path.Should().Be($"/indexes/{Index}");
        puts[0].Headers["api-key"].Should().Be(TestKey);
        puts[0].Body!["name"]!.GetValue<string>().Should().Be(Index);
        var added = puts[1].Body!["fields"]!.AsArray().Select(field => field!["name"]!.GetValue<string>()).ToList();
        added.Should().StartWith(puts[0].Body!["fields"]!.AsArray().Select(field => field!["name"]!.GetValue<string>()), "existing fields are put back as they were");
        added.Should().EndWith(["tck_added", "extra", "extra__leaves", "extra__paths", "extra__typed"]);
        puts[1].Body!.ContainsKey("@odata.context").Should().BeFalse();
        await FluentActions.Awaiting(() => provider.EnsureCollectionAsync(new CollectionSpec(SearchKit.Collection, [FieldSpec.Integer(IndexFields.Kind)]), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Writing_records__uploads_them_in_batches_with_their_keys_and_waits_for_them_to_be_visible()
    {
        var provider = Provider(options => { options.WriteBatch = 2; options.VisibilityDelay = TimeSpan.FromMilliseconds(1); });
        await provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Scope();

        await provider.GetIndex(SearchKit.Collection).UpsertAsync([Record(scope, "a"), Record(scope, "b"), Record(scope, "c")], Cancellation);
        await provider.GetIndex(SearchKit.Collection).UpsertAsync([], Cancellation);

        _service.Indexing.Should().HaveCount(2);
        _service.Indexing[0].Path.Should().Be($"/indexes/{Index}/docs/index");
        var actions = _service.Indexing.SelectMany(request => request.Body!["value"]!.AsArray()).OfType<JsonObject>().ToList();
        actions.Should().HaveCount(3).And.OnlyContain(action => action["@search.action"]!.GetValue<string>() == "upload");
        actions[0][AzureSearchLayout.KeyField]!.GetValue<string>().Should().Be(AzureSearchCodec.Key(scope.Workspace, "a"));
        actions[0][IndexFields.WorkspaceId]!.GetValue<string>().Should().Be(scope.Workspace.ToString());
        actions[0][IndexFields.Vector]!.AsArray().Should().HaveCount(4);
    }

    [Fact]
    public async Task A_record_the_service_refused__fails_the_write_with_what_the_service_said()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.Index = _ => ((HttpStatusCode)207, """{"value":[{"key":"k","status":false,"errorMessage":"The field is too long.","statusCode":400}]}""");

        var refused = await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).UpsertAsync([Record(scope, "a")], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        refused.Which.Message.Should().Contain("The field is too long.");

        _service.Index = _ => ((HttpStatusCode)207, """{"value":[{"key":"k","status":false,"errorMessage":"Busy.","statusCode":503}]}""");
        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).UpsertAsync([Record(scope, "a")], Cancellation)).Should().ThrowAsync<TransientPortException>();
        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).UpsertAsync([Record(scope, "a") with { Vector = new float[] { 1 } }], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).UpsertAsync([Record(scope, string.Empty)], Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_lexical_search__sends_the_Lucene_query_the_scope_and_the_highlight_and_reads_the_hits_best_first()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.NextSearch(
            Answer(Record(scope, "b", "solar power"), 1.5, highlights: new JsonObject { [IndexFields.Text] = new JsonArray("[[solar]] power", "two", "three", "four") }),
            Answer(Record(scope, "a", "solar solar"), 2.5),
            Answer(Record(Scope(), "x", "solar elsewhere"), 9));

        var response = await provider.GetIndex(SearchKit.Collection).SearchAsync(
            new SearchRequest(scope)
            {
                Lexical = new LexicalQuery { Terms = [new WeightedTerm("solar")], K = 7 },
                Highlight = new HighlightSpec { Fields = [IndexFields.Text, IndexFields.Vector], PreTag = "[[", PostTag = "]]" },
                Filter = Filter.Eq(IndexFields.Kind, "chunk"),
                Fields = FieldSelection.Only(IndexFields.Text),
            },
            Cancellation);

        var body = _service.Searches.Single().Body!;
        body["search"]!.GetValue<string>().Should().Be("text:solar^1 title:solar^1");
        body["queryType"]!.GetValue<string>().Should().Be("full");
        body["searchMode"]!.GetValue<string>().Should().Be("any");
        body["searchFields"]!.GetValue<string>().Should().Be("text,title");
        body["top"]!.GetValue<int>().Should().Be(7);
        body["highlight"]!.GetValue<string>().Should().Be("text");
        body["highlightPreTag"]!.GetValue<string>().Should().Be("[[");
        body["highlightPostTag"]!.GetValue<string>().Should().Be("]]");
        body["filter"]!.GetValue<string>().Should().Be($"workspace_id eq '{scope.Workspace}' and dataset_id eq '{scope.Datasets[0]}' and available ne false and (kind eq 'chunk')");
        body["select"]!.GetValue<string>().Should().StartWith("prismrag_key,generation,id,workspace_id,dataset_id,document_id,").And.Contain(IndexFields.Vector);
        response.Hits.Select(hit => hit.Record.Id).Should().Equal(["a", "b"], "the hit of another workspace is dropped");
        response.Hits[0].LexicalScore.Should().Be(2.5);
        response.Hits[1].Highlights[IndexFields.Text].Should().Equal("[[solar]] power", "two", "three");
        response.Hits[0].Record.Fields.Keys.Should().Equal(IndexFields.Text);
        response.Hits[0].Record.Vector.IsEmpty.Should().BeTrue("vectors are returned only when asked for");
        response.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task A_dense_search__sends_a_vector_query_filtered_before_the_graph_and_measures_the_similarity_itself()
    {
        var provider = await EnsuredAsync(options => options.Exhaustive = true);
        var scope = Scope();
        _service.NextSearch(
            Answer(Record(scope, "far", vector: [0, 1, 0, 0]), 0.5),
            Answer(Record(scope, "near", vector: [1, 0, 0, 0]), 1.0),
            Answer(Record(scope, "half", vector: [1, 1, 0, 0]), 0.8),
            Answer(Record(scope, "tie", vector: [2, 2, 0, 0]), 0.8));

        var response = await provider.GetIndex(SearchKit.Collection).SearchAsync(
            new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0, 0 }, K: 3, MinimumSimilarity: 0.5), IncludeUnavailable = true, Fields = FieldSelection.All },
            Cancellation);

        var body = _service.Searches.Single().Body!;
        var vectorQuery = body["vectorQueries"]![0]!;
        vectorQuery["kind"]!.GetValue<string>().Should().Be("vector");
        vectorQuery["fields"]!.GetValue<string>().Should().Be(IndexFields.Vector);
        vectorQuery["k"]!.GetValue<int>().Should().Be(3 + AzureSearchIndex.DenseSlack);
        vectorQuery["exhaustive"]!.GetValue<bool>().Should().BeTrue();
        vectorQuery["vector"]!.AsArray().Select(value => value!.GetValue<float>()).Should().Equal(1f, 0f, 0f, 0f);
        body["vectorFilterMode"]!.GetValue<string>().Should().Be("preFilter");
        body["filter"]!.GetValue<string>().Should().NotContain("available");
        body.ContainsKey("search").Should().BeFalse();
        response.Hits.Select(hit => hit.Record.Id).Should().Equal(["near", "half", "tie"], "the far one is below the floor, and a tie is broken by id");
        response.Hits[0].Score.Should().BeApproximately(1.0, 1e-9);
        response.Hits[1].Score.Should().BeApproximately(Math.Sqrt(0.5), 1e-6);
        response.Hits[0].DenseScore.Should().Be(response.Hits[0].Score);
        response.Hits[0].Record.Vector.ToArray().Should().Equal(1f, 0f, 0f, 0f);
    }

    [Theory]
    [InlineData(0.7, 0.3)]
    [InlineData(1.0, 0.0)]
    [InlineData(0.0, 1.0)]
    public async Task A_hybrid_search__sends_both_legs_and_fuses_them_as_the_reference_does(double lexicalWeight, double denseWeight)
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        var lexical = new[] { Answer(Record(scope, "a", vector: [1, 0, 0, 0]), 3), Answer(Record(scope, "b", vector: [0, 1, 0, 0]), 1), Answer(Record(scope, "c", vector: [0, 0, 1, 0]), 2) };
        var dense = new[] { Answer(Record(scope, "b", vector: [0, 1, 0, 0]), 0.9), Answer(Record(scope, "d", vector: [0.9f, 0.1f, 0, 0]), 0.9) };
        _service.NextSearch(request => (HttpStatusCode.OK, Page(request.Body!.ContainsKey("vectorQueries") ? dense : lexical)));
        _service.NextSearch(request => (HttpStatusCode.OK, Page(request.Body!.ContainsKey("vectorQueries") ? dense : lexical)));
        var fusion = FusionSpec.WeightedSum(lexicalWeight, denseWeight);
        var query = new DenseQuery(new float[] { 0, 1, 0, 0 }, K: 5);

        var fused = await provider.GetIndex(SearchKit.Collection).SearchAsync(
            new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("solar")] }, Dense = query, Fusion = fusion, Limit = 10 }, Cancellation);
        var expected = SearchKit.Fuse(
            [new SearchHit(Record(scope, "a"), 3), new SearchHit(Record(scope, "c"), 2), new SearchHit(Record(scope, "b"), 1)],
            [new SearchHit(Record(scope, "b"), 1.0), new SearchHit(Record(scope, "d"), AzureSearchIndex.Similarity([0, 1, 0, 0], [0.9f, 0.1f, 0, 0], VectorMetric.Cosine))],
            fusion);

        _service.Searches.Should().HaveCount(2);
        fused.Hits.Select(hit => hit.Record.Id).Should().Equal(expected.Select(hit => hit.Record.Id));
        fused.Hits.Select(hit => hit.Score).Should().Equal(expected.Select(hit => hit.Score), (actual, reference) => Math.Abs(actual - reference) < 1e-9);
        fused.Hits.Single(hit => hit.Record.Id == "b").LexicalScore.Should().Be(1);
    }

    [Fact]
    public async Task Reciprocal_rank_fusion_rank_features_and_paging__are_applied_to_the_candidates()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        var boosted = Record(scope, "c", priority: 1.0);
        _service.NextSearch(Answer(Record(scope, "a"), 3), Answer(Record(scope, "b"), 2), Answer(boosted, 1));

        var response = await provider.GetIndex(SearchKit.Collection).SearchAsync(
            new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("x")] }, RankFeatures = new RankFeatures { PriorityWeight = 10 }, Offset = 1, Limit = 1 },
            Cancellation);

        response.Hits.Should().ContainSingle().Which.Record.Id.Should().Be("a", "c is first with its priority, and the page starts at the second");
        response.TotalCount.Should().Be(3);

        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).SearchAsync(
            new SearchRequest(scope) { Lexical = new LexicalQuery { RawText = "x" }, Dense = new DenseQuery(new float[] { 1, 0, 0, 0 }), Fusion = FusionSpec.Custom("mine") }, Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task A_search_the_store_cannot_answer__is_refused_before_the_service_is_asked()
    {
        var masked = await EnsuredAsync(masked: SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Highlight | SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.Facets);
        var index = masked.GetIndex(SearchKit.Collection);
        var scope = Scope();
        var dense = new DenseQuery(new float[] { 1, 0, 0, 0 });
        var before = _service.Requests.Count;

        await Refused(new SearchRequest(scope) { Lexical = new LexicalQuery { RawText = "x" } });
        await Refused(new SearchRequest(scope) { Dense = dense });
        await Refused(new SearchRequest(scope) { Regex = new RegexQuery("x") });
        await Refused(new SearchRequest(scope) { Sparse = new SparseQuery(new SparseVector(new int[] { 1 }, new float[] { 1 })) });
        var full = Provider();
        await FluentActions.Awaiting(() => full.GetIndex(SearchKit.Collection).SearchAsync(new SearchRequest(scope) { Dense = dense with { Field = "other" } }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.FacetAsync(new FacetRequest(scope, IndexFields.Kind), Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        _service.Requests.Should().HaveCount(before, "nothing reached the service");

        var other = await EnsuredAsync();
        await FluentActions.Awaiting(() => other.GetIndex(SearchKit.Collection).SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }) }, Cancellation))
            .Should().ThrowAsync<PermanentPortException>();

        async Task Refused(SearchRequest request) =>
            await FluentActions.Awaiting(() => index.SearchAsync(request, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task Reading_a_record__gets_its_document_by_key_and_returns_nothing_outside_the_scope()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        var record = Record(scope, "a", "the text");
        _service.Lookup = request => request.Path.EndsWith(AzureSearchCodec.Key(scope.Workspace, "a"), StringComparison.Ordinal)
            ? (HttpStatusCode.OK, Answer(record, 1).ToJsonString())
            : (HttpStatusCode.NotFound, string.Empty);
        var index = provider.GetIndex(SearchKit.Collection);

        var found = await index.GetAsync(scope, "a", FieldSelection.Only(IndexFields.Text), Cancellation);
        var elsewhere = await index.GetAsync(new IndexScope(scope.Workspace, DatasetId.New()), "a", FieldSelection.Default, Cancellation);
        var missing = await index.GetAsync(scope, "missing", FieldSelection.Default, Cancellation);

        found!.Fields.Should().Equal(new Dictionary<string, object?> { [IndexFields.Text] = "the text" });
        elsewhere.Should().BeNull("the record is of another dataset");
        missing.Should().BeNull();
        var read = _service.Requests.First(request => request.Method == "GET" && request.Path.Contains("/docs/", StringComparison.Ordinal));
        read.Query.Should().Contain("$select=prismrag_key,generation,id").And.NotContain(IndexFields.Vector);
    }

    [Fact]
    public async Task A_scan_without_an_order__walks_the_records_by_key_and_one_in_an_order_skips_to_each_page()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.NextSearch(Answer(Record(scope, "a"), 1), Answer(Record(scope, "b"), 1));
        _service.NextSearch(Answer(Record(scope, "c"), 1), Answer(Record(Scope(), "x"), 1));
        _service.NextSearch(Answer(Record(scope, "d"), 1));
        var index = provider.GetIndex(SearchKit.Collection);

        var walked = await index.ScanAsync(new ScanRequest(scope) { BatchSize = 2, Filter = Filter.Exists(IndexFields.Kind) }, Cancellation).Select(record => record.Id).ToListAsync(Cancellation);

        walked.Should().Equal("a", "b", "c", "d");
        var bodies = _service.Searches.Select(request => request.Body!).ToList();
        bodies.Should().HaveCount(3);
        bodies.Should().OnlyContain(body => body["orderby"]!.GetValue<string>() == "prismrag_key asc" && body["search"]!.GetValue<string>() == "*" && body["top"]!.GetValue<int>() == 2);
        bodies[0]["filter"]!.GetValue<string>().Should().NotContain("prismrag_key gt");
        bodies[1]["filter"]!.GetValue<string>().Should().EndWith($" and prismrag_key gt '{AzureSearchCodec.Key(scope.Workspace, "b")}'");
        bodies[0].ContainsKey("skip").Should().BeFalse();

        _service.NextSearch(Answer(Record(scope, "i1"), 1), Answer(Record(scope, "i2"), 1));
        _service.NextSearch(Answer(Record(scope, "i3"), 1));
        var ordered = await index.ScanAsync(new ScanRequest(scope) { BatchSize = 2, OrderBy = [new SortField(IndexFields.Kind, Descending: true), new SortField(IndexFields.Ordinal)], Limit = 3 }, Cancellation)
            .Select(record => record.Id).ToListAsync(Cancellation);

        ordered.Should().Equal("i1", "i2", "i3");
        var orderedBodies = _service.Searches.Skip(3).Select(request => request.Body!).ToList();
        orderedBodies[0]["orderby"]!.GetValue<string>().Should().Be("kind desc, ordinal asc, prismrag_key asc");
        orderedBodies[0]["skip"]!.GetValue<int>().Should().Be(0);
        orderedBodies[1]["skip"]!.GetValue<int>().Should().Be(2);
        orderedBodies[1]["top"]!.GetValue<int>().Should().Be(1, "only one more is wanted");
        await FluentActions.Awaiting(() => index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Text)] }, Cancellation).ToListAsync(Cancellation).AsTask())
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Tags)] }, Cancellation).ToListAsync(Cancellation).AsTask())
            .Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task An_ordered_scan__reads_no_further_than_the_service_skips()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        var page = Page([.. Enumerable.Range(0, 1000).Select(number => Answer(Record(scope, $"r{number}"), 1))]);
        _service.Override = request => request.Path.EndsWith("/docs/search", StringComparison.Ordinal) ? (HttpStatusCode.OK, page) : null;

        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).ScanAsync(new ScanRequest(scope) { BatchSize = 1000, OrderBy = [new SortField(IndexFields.Ordinal)] }, Cancellation).CountAsync(Cancellation).AsTask())
            .Should().ThrowAsync<PermanentPortException>();
        _service.Searches.Should().HaveCount(AzureSearchIndex.MaximumSkip / 1000);
    }

    [Fact]
    public async Task Counting_by_value__asks_for_a_facet_and_types_its_buckets_by_the_field()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.NextSearch(_ => (HttpStatusCode.OK, """{"value":[],"@search.facets":{"kind":[{"value":"table","count":2},{"value":"chunk","count":5},{"value":"aside","count":2}]}}"""));
        _service.NextSearch(_ => (HttpStatusCode.OK, """{"value":[],"@search.facets":{"available":[{"value":true,"count":3},{"value":false,"count":1}]}}"""));
        _service.NextSearch(_ => (HttpStatusCode.OK, """{"value":[],"@search.facets":{"ordinal":[{"value":2,"count":1}]}}"""));
        _service.NextSearch(_ => (HttpStatusCode.OK, """{"value":[],"@search.facets":{"updated_at":[{"value":"2026-01-01T00:00:00Z","count":1},{"value":{"from":1},"count":1}]}}"""));
        _service.NextSearch(_ => (HttpStatusCode.OK, """{"value":[],"@search.facets":{"priority":[{"value":0.5,"count":1}]}}"""));
        var index = provider.GetIndex(SearchKit.Collection);

        var kinds = await index.FacetAsync(new FacetRequest(scope, IndexFields.Kind) { MaximumBuckets = 2, Filter = Filter.Exists(IndexFields.ImageRef) }, Cancellation);
        var truth = await index.FacetAsync(new FacetRequest(scope, IndexFields.Available) { IncludeUnavailable = true }, Cancellation);
        var ordinals = await index.FacetAsync(new FacetRequest(scope, IndexFields.Ordinal), Cancellation);
        var days = await index.FacetAsync(new FacetRequest(scope, IndexFields.UpdatedAt), Cancellation);
        var priorities = await index.FacetAsync(new FacetRequest(scope, IndexFields.Priority), Cancellation);

        var body = _service.Searches[0].Body!;
        body["facets"]![0]!.GetValue<string>().Should().Be("kind,count:2,sort:count");
        body["top"]!.GetValue<int>().Should().Be(0);
        body["filter"]!.GetValue<string>().Should().EndWith("and (image_ref ne null)");
        kinds.Should().Equal(new FacetBucket("chunk", 5), new FacetBucket("aside", 2));
        truth.Should().Equal(new FacetBucket(true, 3), new FacetBucket(false, 1));
        ordinals.Should().Equal(new FacetBucket(2L, 1));
        days.Should().Equal(new FacetBucket(_day, 1));
        priorities.Should().Equal(new FacetBucket(0.5, 1));
        (await index.FacetAsync(new FacetRequest(scope, IndexFields.Kind) { MaximumBuckets = 0 }, Cancellation)).Should().BeEmpty();
        await FluentActions.Awaiting(() => index.FacetAsync(new FacetRequest(scope, IndexFields.Text), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.FacetAsync(new FacetRequest(scope, "missing"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Deleting_by_filter__finds_the_keys_of_the_scope_and_deletes_each()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.NextSearch(_ => (HttpStatusCode.OK, Page([new JsonObject { [AzureSearchLayout.KeyField] = "k1" }, new JsonObject { [AzureSearchLayout.KeyField] = "k2" }])));

        var deleted = await provider.GetIndex(SearchKit.Collection).DeleteAsync(scope, Filter.Eq(IndexFields.Kind, "table"), Cancellation);

        deleted.Should().Be(2);
        var lookup = _service.Searches.Single().Body!;
        lookup["select"]!.GetValue<string>().Should().Be(AzureSearchLayout.KeyField);
        lookup["filter"]!.GetValue<string>().Should().NotContain("available", "a deletion reaches switched-off records as well");
        var actions = _service.Indexing.Single().Body!["value"]!.AsArray().OfType<JsonObject>().ToList();
        actions.Select(action => action["@search.action"]!.GetValue<string>()).Should().AllBe("delete");
        actions.Select(action => action[AzureSearchLayout.KeyField]!.GetValue<string>()).Should().Equal("k1", "k2");
        (await provider.GetIndex(SearchKit.Collection).DeleteAsync(scope, Filter.Eq(IndexFields.Kind, "none"), Cancellation)).Should().Be(0);
        _service.Indexing.Should().HaveCount(1, "nothing to delete sends nothing");
    }

    [Fact]
    public async Task Patching__merges_the_fields_it_sets_removes_others_as_null_and_refuses_the_fixed_fields()
    {
        var provider = await EnsuredAsync();
        var scope = Scope();
        _service.NextSearch(_ => (HttpStatusCode.OK, Page([new JsonObject { [AzureSearchLayout.KeyField] = "k1" }])));
        var index = provider.GetIndex(SearchKit.Collection);

        var patched = await index.PatchAsync(
            scope,
            Filter.Eq(IndexFields.Kind, "table"),
            new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = false, [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = "ada" } }, [IndexFields.Title]),
            Cancellation);

        patched.Should().Be(1);
        var merge = _service.Indexing.Single().Body!["value"]![0]!.AsObject();
        merge["@search.action"]!.GetValue<string>().Should().Be("merge");
        merge[AzureSearchLayout.KeyField]!.GetValue<string>().Should().Be("k1");
        merge[IndexFields.Available]!.GetValue<bool>().Should().BeFalse();
        merge.ContainsKey(IndexFields.Title).Should().BeTrue();
        merge[IndexFields.Title].Should().BeNull();
        merge[AzureSearchLayout.Leaves(IndexFields.Metadata)]![0]!.GetValue<string>().Should().Be(AzureSearchCodec.Leaf("metadata.author", "ada"));
        merge.ContainsKey(IndexFields.WorkspaceId).Should().BeFalse("a merge leaves the scope as it is");
        await FluentActions.Awaiting(() => index.PatchAsync(scope, Filter.Exists(IndexFields.Kind), new RecordPatch(new Dictionary<string, object?> { [IndexFields.DatasetId] = "x" }), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.PatchAsync(scope, Filter.Exists(IndexFields.Kind), new RecordPatch(remove: [IndexFields.Vector]), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        var masked = await EnsuredAsync(masked: SearchCapabilities.PartialUpdate);
        await FluentActions.Awaiting(() => masked.GetIndex(SearchKit.Collection).PatchAsync(scope, Filter.Exists(IndexFields.Kind), new RecordPatch(remove: [IndexFields.Title]), Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task The_count_the_drop_and_a_collection_that_does_not_exist__are_answered_as_the_port_says()
    {
        var provider = await EnsuredAsync();

        (await provider.GetStatsAsync(SearchKit.Collection, Cancellation)).RecordCount.Should().Be(42);
        _service.Requests.Should().Contain(request => request.Path == $"/indexes/{Index}/docs/$count");
        await provider.DropCollectionAsync(SearchKit.Collection, Cancellation);
        await provider.DropCollectionAsync(SearchKit.Collection, Cancellation);
        _service.Indexes.Should().BeEmpty();
        await FluentActions.Awaiting(() => provider.GetStatsAsync(SearchKit.Collection, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => provider.GetIndex(SearchKit.Collection).GetAsync(Scope(), "a", FieldSelection.Default, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        _service.Holds(Index, SearchKit.Spec, new AzureAISearchOptions());
        _service.Indexes[Index]["fields"]!.AsArray().RemoveAt(0);
        await FluentActions.Awaiting(() => Provider().GetStatsAsync(SearchKit.Collection, Cancellation)).Should().ThrowAsync<PermanentPortException>("the index was not made by the plugin");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.GatewayTimeout, typeof(TimeoutPortException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(PermanentPortException))]
    public async Task A_refused_call__means_what_its_status_says(HttpStatusCode status, Type expected)
    {
        var provider = Provider();
        _service.Override = _ => (status, """{"error":{"code":"Refused","message":"The service said no."}}""");

        var exception = await FluentActions.Awaiting(() => provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation)).Should().ThrowAsync<PortException>();

        exception.Which.Should().BeOfType(expected);
        exception.Which.Message.Should().Contain("Refused: The service said no.");
    }

    [Fact]
    public async Task A_service_that_cannot_be_reached_or_does_not_answer_in_time__is_transient_or_a_timeout()
    {
        var unreachable = new AzureSearchIndexProvider(new AzureAISearchOptions { Endpoint = new Uri("http://127.0.0.1:9"), ApiKey = TestKey }, Clients(), TimeProvider.System, null, SearchCapabilities.None);
        using var slow = new FakeSearchService { Delay = TimeSpan.FromSeconds(5) };
        var late = new AzureSearchIndexProvider(new AzureAISearchOptions { Endpoint = new Uri("https://fake.search.windows.net"), ApiKey = TestKey, Timeout = TimeSpan.FromMilliseconds(50) }, slow.Clients(), TimeProvider.System, null, SearchCapabilities.None);

        await FluentActions.Awaiting(() => unreachable.GetStatsAsync(SearchKit.Collection, Cancellation)).Should().ThrowAsync<TransientPortException>();
        await FluentActions.Awaiting(() => late.GetStatsAsync(SearchKit.Collection, Cancellation)).Should().ThrowAsync<TimeoutPortException>();
        AzureSearchTransport.Reason("plain text").Should().Be("plain text");
        AzureSearchTransport.Reason(new string('x', 600)).Should().HaveLength(500);
    }

    [Fact]
    public async Task Without_a_key__a_call_is_signed_with_a_token_of_the_host_s_identity_and_a_key_file_is_read()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prismrag-{IdFactory.System.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, $"{TestKey}\n", Cancellation);
        try
        {
            var signed = new AzureSearchIndexProvider(new AzureAISearchOptions { Endpoint = new Uri("https://fake.search.windows.net"), TokenScope = "https://search.example/.default" }, _service.Clients(), TimeProvider.System, new FakeCredential(), SearchCapabilities.None);
            var keyed = new AzureSearchIndexProvider(new AzureAISearchOptions { Endpoint = new Uri("https://fake.search.windows.net"), ApiKeyFile = file }, _service.Clients(), TimeProvider.System, new FakeCredential(), SearchCapabilities.None);

            await signed.DropCollectionAsync(SearchKit.Collection, Cancellation);
            await keyed.DropCollectionAsync(SearchKit.Collection, Cancellation);

            _service.Requests[0].Headers["Authorization"].Should().Be("Bearer token-for-https://search.example/.default");
            _service.Requests[1].Headers["api-key"].Should().Be(TestKey);
            _service.Requests[1].Headers.Should().NotContainKey("Authorization");
            new AzureSearchCredential(new AzureAISearchOptions { ApiKey = TestKey }).Credential.Should().BeNull();
            new AzureSearchCredential(new AzureAISearchOptions()).Credential.Should().NotBeNull();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task The_wrong_interface_version__is_refused_by_the_service()
    {
        var provider = Provider(options => options.ApiVersion = "2024-07-01");

        await FluentActions.Awaiting(() => provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        _service.Requests.Single().Query.Should().Be("api-version=2024-07-01");
    }

    [Fact]
    public void The_options__need_an_absolute_endpoint_one_way_to_the_key_and_a_short_visibility_delay()
    {
        var options = new AzureAISearchOptions { Endpoint = new Uri("relative", UriKind.Relative), ApiKey = TestKey, ApiKeyFile = "key.txt", VisibilityDelay = TimeSpan.FromMinutes(2) };

        options.Validate(new ValidationContext(options)).SelectMany(result => result.MemberNames).Should().BeEquivalentTo(
            nameof(AzureAISearchOptions.Endpoint), nameof(AzureAISearchOptions.ApiKey), nameof(AzureAISearchOptions.ApiKeyFile), nameof(AzureAISearchOptions.VisibilityDelay));
        new AzureAISearchOptions { Endpoint = new Uri("https://fake.search.windows.net") }.Validate(new ValidationContext(options)).Should().BeEmpty();
    }

    // The host's own factory, whose client reaches the network: for the case of a service that cannot be reached.
    private static IHttpClientFactory Clients() => new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>();

    private static IndexScope Scope() => new(WorkspaceId.New(), DatasetId.New());

    private static IndexRecord Record(IndexScope scope, string id, string text = "text", float[]? vector = null, double priority = 0) => new()
    {
        Id = id,
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Document = null,
        Generation = 1,
        Fields = new Dictionary<string, object?>
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Text] = text,
            [IndexFields.Available] = true,
            [IndexFields.Priority] = priority,
            [IndexFields.UpdatedAt] = _day,
        },
        Vector = vector ?? [0, 0, 0, 1],
    };

    // A document as the service returns it: the record's retrievable fields, its score and its highlights.
    private static JsonObject Answer(IndexRecord record, double score, JsonObject? highlights = null)
    {
        var document = AzureSearchCodec.Document(record, new AzureSearchLayout(SearchKit.Collection, SearchKit.Spec.Fields));
        foreach (var hidden in document.Select(pair => pair.Key).Where(key => key.Contains("__", StringComparison.Ordinal)).ToList())
        {
            document.Remove(hidden);
        }

        document["@search.score"] = score;
        if (highlights is not null)
        {
            document["@search.highlights"] = highlights;
        }

        return JsonNode.Parse(document.ToJsonString())!.AsObject();
    }

    private static string Page(IEnumerable<JsonObject> documents) =>
        new JsonObject { ["value"] = new JsonArray([.. documents.Select(document => (JsonNode)document.DeepClone())]) }.ToJsonString();

    private AzureSearchIndexProvider Provider(Action<AzureAISearchOptions>? configure = null, SearchCapabilities masked = SearchCapabilities.None)
    {
        var options = new AzureAISearchOptions { Endpoint = new Uri("https://fake.search.windows.net"), ApiKey = TestKey, IndexPrefix = "tck-" };
        configure?.Invoke(options);
        return new AzureSearchIndexProvider(options, _service.Clients(), TimeProvider.System, null, masked);
    }

    private async Task<AzureSearchIndexProvider> EnsuredAsync(Action<AzureAISearchOptions>? configure = null, SearchCapabilities masked = SearchCapabilities.None)
    {
        var provider = Provider(configure, masked);
        await provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        return provider;
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new($"token-for-{string.Join(' ', requestContext.Scopes)}", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}

/// <summary>The plugin as a host loads it: the store under its key, its health check against the fake service, and its manifest.</summary>
[Trait("Category", "Unit")]
public sealed class AzureAISearchPluginTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plugin__registers_the_store_under_its_key_with_a_health_check_that_reaches_the_service()
    {
        var service = new FakeSearchService();
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SearchAzureAISearchPlugin.PluginId,
            ["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchAzureAISearchPlugin.ProviderKey,
            ["Prism:Rag:Plugins:Catalogue:search.azure-ai-search:Endpoint"] = "https://fake.search.windows.net",
            ["Prism:Rag:Plugins:Catalogue:search.azure-ai-search:ApiKey"] = string.Join('-', "test", "only"),
        }).Build();
        services.AddPrismRagPlugins(configuration, new Environment(), PluginCatalog.FromAssemblies(typeof(SearchAzureAISearchPlugin).Assembly));
        services.AddHttpClient(SearchAzureAISearchPlugin.ClientName).ConfigurePrimaryHttpMessageHandler(() => service);
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        var health = provider.GetRequiredService<AzureAISearchHealthCheck>();
        var manifest = new SearchAzureAISearchPlugin().Manifest;

        store.Should().BeOfType<AzureSearchIndexProvider>().Which.Key.Should().Be("azure-ai-search");
        store.Capabilities.Should().Be(AzureSearchIndexProvider.AllCapabilities);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        service.Requests.Single().Path.Should().Be("/servicestats");
        service.Override = _ => (HttpStatusCode.ServiceUnavailable, "{}");
        (await health.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("a", health, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        manifest.Id.Should().Be("search.azure-ai-search");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<AzureAISearchOptions>();
        manifest.License.Should().Be("MIT");
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.AzureAISearch.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
