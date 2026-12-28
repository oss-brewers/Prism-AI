using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Search.Engines;
using PrismRag.SharedKernel.Ids;
using PortFilter = PrismRag.Abstractions.Search.Filter;

namespace PrismRag.Plugins.Search.Elasticsearch.Tests;

/// <summary>The shared engine source without a server: the filter and lexical translations, the layout, the codec and the dialect.</summary>
[Trait("Category", "Unit")]
public sealed class EngineTranslatorTests
{
    private static readonly EngineLanguages _languages = new(["en", "de"]);

    private static readonly EngineLayout _layout = new(new CollectionName("chunks_d3"),
    [
        FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Integer(IndexFields.Ordinal),
        FieldSpec.Boolean(IndexFields.Available), FieldSpec.DateTime(IndexFields.UpdatedAt), FieldSpec.Json(IndexFields.Metadata), FieldSpec.Float(IndexFields.Priority),
        FieldSpec.DenseVector(IndexFields.Vector, 3), FieldSpec.SparseVector(SparseQuery.DefaultField),
    ]);

    [Fact]
    public void A_filter__becomes_term_range_wildcard_prefix_and_exists_tests_on_the_right_fields()
    {
        var day = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1));
        var document = DocumentId.New();

        Json(PortFilter.Eq(IndexFields.Kind, "table")).Should().Be("""{"term":{"kind":"table"}}""");
        Json(PortFilter.Eq(IndexFields.DocumentId, document.Value.ToString())).Should().Be("{\"term\":{\"document_id\":\"" + document + "\"}}");
        Json(PortFilter.In(IndexFields.Ordinal, 1, 2)).Should().Be("""{"terms":{"ordinal":[1,2]}}""");
        Json(PortFilter.In(IndexFields.Kind)).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.In(IndexFields.Kind, PrismRag.Abstractions.Search.FilterValue.Null)).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.Range(IndexFields.UpdatedAt, to: day, includeTo: false)).Should().Be("""{"range":{"updated_at":{"lt":"2026-01-02T02:04:05.0000000Z"}}}""");
        Json(PortFilter.Range(IndexFields.Ordinal)).Should().Be("""{"exists":{"field":"ordinal"}}""");
        Json(PortFilter.Contains(IndexFields.Kind, "a*b?c\\")).Should().Be("""{"wildcard":{"kind":{"value":"*a\\*b\\?c\\\\*"}}}""");
        Json(PortFilter.StartsWith(IndexFields.Kind, "ta")).Should().Be("""{"prefix":{"kind":{"value":"ta"}}}""");
        Json(PortFilter.EndsWith(IndexFields.Kind, "le")).Should().Be("""{"wildcard":{"kind":{"value":"*le"}}}""");
        Json(PortFilter.Exists(IndexFields.Text)).Should().Contain("prismrag__text__en").And.Contain("prismrag__text__und");
        Json(PortFilter.Eq(IndexFields.Kind, PrismRag.Abstractions.Search.FilterValue.Null)).Should().Be("""{"bool":{"must_not":[{"exists":{"field":"kind"}}]}}""");
        Json(PortFilter.And()).Should().Be("""{"match_all":{}}""");
        Json(PortFilter.Or()).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.Eq(IndexFields.Vector, 1)).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.Range("missing", 1)).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.StartsWith("missing", "x")).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.Contains("missing", "x")).Should().Be("""{"match_none":{}}""");
        Json(PortFilter.Exists("missing")).Should().Be("""{"match_none":{}}""");
    }

    [Fact]
    public void A_path_into_a_JSON_field__is_tested_on_the_leaves()
    {
        Json(PortFilter.Eq("metadata.author", "ada")).Should().Be("{\"term\":{\"prismrag__json\":\"metadata.author\\u001Fada\"}}");
        Json(PortFilter.Eq("metadata.flag", true)).Should().Be("{\"term\":{\"prismrag__json\":\"metadata.flag\\u001Ftrue\"}}");
        Json(PortFilter.Eq("metadata.year", 2020)).Should().Contain("\"nested\"").And.Contain("\"prismrag__typed.n\":2020");
        Json(PortFilter.In("metadata.year", 1, 2)).Should().Contain("\"should\"");
        Json(PortFilter.Range("metadata.at", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))).Should().Contain("prismrag__typed.d").And.Contain("\"gte\":\"2026-01-01T00:00:00.0000000Z\"");
        Json(PortFilter.Range("metadata.name", "a", "c", includeFrom: false)).Should().Contain("\"gt\":\"metadata.name\\u001Fa\"").And.Contain("\"prefix\"");
        Json(PortFilter.Range("metadata.name", from: null, to: null)).Should().Contain("\"prefix\"");
        Json(PortFilter.StartsWith("metadata.name", "ab")).Should().Be("{\"prefix\":{\"prismrag__json\":{\"value\":\"metadata.name\\u001Fab\"}}}");
        Json(PortFilter.EndsWith("metadata.name", "ab")).Should().Be("{\"wildcard\":{\"prismrag__json\":{\"value\":\"metadata.name\\u001F*ab\"}}}");
        Json(PortFilter.Exists(IndexFields.Metadata)).Should().Contain("metadata\\u001F").And.Contain("\"metadata.\"");
    }

    [Fact]
    public void The_scope__names_the_workspace_and_datasets_and_leaves_out_what_is_switched_off()
    {
        var scope = new IndexScope(TenantId.New(), DatasetId.New(), DatasetId.New());

        var available = EngineQueries.Scope(scope, includeUnavailable: false, null, _layout, _languages).ToJsonString();
        var all = EngineQueries.Scope(scope, includeUnavailable: true, PortFilter.Eq(IndexFields.Kind, "x"), _layout, _languages).ToJsonString();

        available.Should().Contain(scope.Workspace.ToString()).And.Contain(scope.Datasets[1].ToString()).And.Contain("must_not");
        all.Should().NotContain("must_not").And.Contain("\"kind\":\"x\"");
        EngineQueries.Sort([new SortField(IndexFields.Ordinal, Descending: true)], _layout).ToJsonString()
            .Should().Be("""[{"ordinal":{"order":"desc","missing":"_first","unmapped_type":"keyword"}},{"id":{"order":"asc"}}]""");
        FluentActions.Invoking(() => EngineQueries.Sort([new SortField(IndexFields.Vector)], _layout)).Should().Throw<PermanentPortException>();
        EngineQueries.SourceExcludes(_layout, withVector: false).Should().Be("prismrag__%2A,vector");
        EngineQueries.SourceExcludes(_layout, withVector: true).Should().Be("prismrag__%2A");
    }

    [Fact]
    public void The_lexical_leg__matches_each_term_in_every_language_copy_with_its_weight_and_the_share_rounded_up()
    {
        var query = EngineLexical.Query(
            new LexicalQuery { Terms = [new("solar", 2), new("power"), new(" ")], Phrases = [new PhraseTerm(["solar", "power"], Slop: 1, Weight: 3)], MinimumShouldMatch = 0.5, Fields = [new FieldBoost(IndexFields.Title, 10), new FieldBoost(IndexFields.Kind)] },
            _layout,
            _languages)!.ToJsonString();

        query.Should().Contain("\"minimum_should_match\":1").And.Contain("prismrag__title__de^10").And.Contain("\"boost\":2").And.Contain("\"slop\":1").And.Contain("\"type\":\"phrase\"").And.NotContain("kind");
        EngineLexical.Query(new LexicalQuery { Terms = [new("a"), new("b"), new("c")], MinimumShouldMatch = 0.5 }, _layout, _languages)!.ToJsonString().Should().Contain("\"minimum_should_match\":2");
        EngineLexical.Query(new LexicalQuery { Phrases = [new PhraseTerm(["a", "b"])] }, _layout, _languages)!.ToJsonString().Should().Contain("\"should\"").And.NotContain("\"must\"");
        EngineLexical.Query(new LexicalQuery { RawText = "café au lait" }, _layout, _languages)!["multi_match"]!["query"]!.GetValue<string>().Should().Be("café au lait");
        EngineLexical.Query(new LexicalQuery { RawText = " " }, _layout, _languages).Should().BeNull();
        EngineLexical.Query(new LexicalQuery { Terms = [new("a")], Fields = [new FieldBoost(IndexFields.Kind)] }, _layout, _languages).Should().BeNull();
    }

    [Fact]
    public void Highlights__are_asked_of_the_copies_and_read_back_by_field()
    {
        var spec = EngineLexical.Highlight(new HighlightSpec { Fields = [IndexFields.Text, IndexFields.Kind], PreTag = "[", PostTag = "]", FragmentSize = 50, MaximumFragments = 2 }, _layout);
        var fragments = EngineLexical.Fragments(JsonNode.Parse("""{"prismrag__text__en":["a [b]"],"prismrag__text__und":["c"],"other":["x"]}""")!.AsObject());

        spec.ToJsonString().Should().Be("""{"pre_tags":["["],"post_tags":["]"],"fragment_size":50,"number_of_fragments":2,"fields":{"prismrag__text__*":{}}}""");
        fragments.Should().ContainKey(IndexFields.Text).WhoseValue.Should().Equal("a [b]", "c");
        fragments.Should().HaveCount(1);
        EngineLexical.Fragments(null).Should().BeEmpty();
    }

    [Fact]
    public void The_layout__round_trips_extends_and_maps_each_field_type()
    {
        var read = EngineLayout.Read(_layout.Name, _layout.Serialise());
        var extended = read.Extend(new CollectionSpec(_layout.Name, [FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Keyword("added")]));
        var mapping = _layout.Mapping(new ElasticsearchDialect(new ElasticsearchSearchOptions()), _languages);
        var properties = mapping["properties"]!.AsObject();

        read.Fields.Should().BeEquivalentTo(_layout.Fields);
        read.Extend(new CollectionSpec(_layout.Name, [FieldSpec.Keyword(IndexFields.Kind)])).Should().BeSameAs(read);
        extended.Fields.Should().HaveCount(_layout.Fields.Count + 1);
        properties[IndexFields.Text]!["ignore_above"]!.GetValue<int>().Should().Be(EngineLayout.ExactTextLength);
        properties["prismrag__text__de"]!["analyzer"]!.GetValue<string>().Should().Be("german");
        properties["prismrag__text__und"]!["analyzer"]!.GetValue<string>().Should().Be("standard");
        properties[IndexFields.Metadata]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        properties[IndexFields.Priority]!["type"]!.GetValue<string>().Should().Be("double");
        properties[IndexFields.Vector]!["similarity"]!.GetValue<string>().Should().Be("cosine");
        mapping["_routing"]!["required"]!.GetValue<bool>().Should().BeTrue();
        _layout.JsonFieldOf("metadata.author").Should().Be(IndexFields.Metadata);
        _layout.JsonFieldOf(IndexFields.Metadata).Should().Be(IndexFields.Metadata);
        _layout.JsonFieldOf(IndexFields.Kind).Should().BeNull();
        _layout.JsonFieldOf("kind.x").Should().BeNull();
        EngineLayout.TextFieldOf("prismrag__heading_path__en").Should().Be("heading_path");
        EngineLayout.TextFieldOf("text").Should().BeNull();
        EngineLayout.TextFieldOf("prismrag__x").Should().BeNull();
        new EngineLayout(_layout.Name, [FieldSpec.DenseVector("other", 2)]).Vector!.Name.Should().Be("other");
        new EngineLayout(_layout.Name, [FieldSpec.Keyword("k")]).Vector.Should().BeNull();
    }

    [Fact]
    public void A_record_id__names_its_document_with_the_tenant__and_a_long_one_by_its_hash()
    {
        var workspace = new TenantId("acme.eu-1");

        EngineLayout.DocumentId(workspace, "c1").Should().Be("acme.eu-1:c1");
        EngineLayout.DocumentId(workspace, new string('x', 600)).Should().StartWith("acme.eu-1:#").And.HaveLength(9 + 2 + 64);
        EngineLayout.DocumentId(TenantId.New(), "c1").Should().NotBe(EngineLayout.DocumentId(workspace, "c1"));
    }

    [Fact]
    public void Languages__are_keyed_by_their_primary_subtag_and_fall_back_to_the_standard_analyser()
    {
        _languages.Keys.Should().Equal("en", "de", "und");
        _languages.KeyOf("EN-gb").Should().Be("en");
        _languages.KeyOf("fr").Should().Be("und");
        _languages.KeyOf(42).Should().Be("und");
        EngineLanguages.IsSupported("ja").Should().BeTrue();
        EngineLanguages.IsSupported("xx").Should().BeFalse();
        EngineLanguages.AnalyzerOf("zh").Should().Be("cjk");
        new EngineLanguages(["xx", "en", "en"]).Keys.Should().Equal("en", "und");
    }

    [Fact]
    public void A_record__becomes_a_document_with_its_copies_and_leaves__and_comes_back_typed()
    {
        var workspace = TenantId.New();
        var record = new IndexRecord
        {
            Id = "r1",
            Workspace = workspace,
            Dataset = DatasetId.New(),
            Document = DocumentId.New(),
            Generation = 3,
            Fields = new Dictionary<string, object?>
            {
                [IndexFields.Text] = "Häuser",
                [IndexFields.Language] = "de",
                [IndexFields.Ordinal] = 7,
                [IndexFields.Priority] = 1,
                [IndexFields.Available] = true,
                [IndexFields.UpdatedAt] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
                [IndexFields.Metadata] = new Dictionary<string, object?> { ["n"] = 1.5, ["list"] = new object?[] { "a", null, 2 }, ["nested"] = new System.Collections.Hashtable { ["deep"] = true } },
                ["guid"] = Guid.Empty,
                ["json"] = JsonSerializer.SerializeToElement(new { a = 1 }),
                ["nothing"] = JsonSerializer.SerializeToElement<object?>(null),
                ["node"] = JsonNode.Parse("[1]"),
                ["large"] = ulong.MaxValue,
                ["other"] = new Uri("https://example.org"),
                [EngineLayout.InternalPrefix + "x"] = "dropped",
            },
            Vector = new float[] { 1, 2, 3 },
        };

        var document = EngineCodec.Document(record, _layout, _languages);
        var back = EngineCodec.Record(JsonNode.Parse(document.ToJsonString())!.AsObject(), _layout, withVector: true);

        document["prismrag__text__de"]!.GetValue<string>().Should().Be("Häuser");
        document[EngineLayout.JsonLeaves]!.AsArray().Select(leaf => leaf!.GetValue<string>()).Should().Contain(["metadata.n\u001f1.5", "metadata.list\u001fa", "metadata.list\u001f2", "metadata.nested.deep\u001ftrue"]);
        document[EngineLayout.TypedLeaves]!.AsArray().Should().HaveCount(2);
        document.ContainsKey(EngineLayout.InternalPrefix + "x").Should().BeFalse();
        back.Id.Should().Be("r1");
        back.Workspace.Should().Be(workspace);
        back.Document.Should().Be(record.Document);
        back.Generation.Should().Be(3);
        back.Vector.ToArray().Should().Equal(1, 2, 3);
        back.Fields[IndexFields.Ordinal].Should().Be(7L);
        back.Fields[IndexFields.Priority].Should().Be(1.0);
        back.Fields[IndexFields.UpdatedAt].Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        back.Fields["guid"].Should().Be(Guid.Empty.ToString());
        back.Fields["large"].Should().Be((double)ulong.MaxValue);
        back.Fields["nothing"].Should().BeNull();
        back.Fields[IndexFields.Metadata].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>();
        FluentActions.Invoking(() => EngineCodec.Node(double.NaN)).Should().Throw<PermanentPortException>();
    }

    [Fact]
    public void Stored_values__are_read_by_their_field_type()
    {
        EngineCodec.Value(JsonNode.Parse("[1, 2.0]"), FieldSpec.Integer("i", isArray: true)).Should().BeEquivalentTo(new[] { 1L, 2L });
        EngineCodec.Value(JsonNode.Parse("""["a", 1]"""), FieldSpec.Keyword("k", isArray: true)).Should().BeEquivalentTo(new[] { "a", "1" });
        EngineCodec.Value(JsonNode.Parse("[true]"), null).Should().BeEquivalentTo(new object[] { true });
        EngineCodec.Value(JsonNode.Parse("3"), FieldSpec.Float("f")).Should().Be(3.0);
        EngineCodec.Value(JsonNode.Parse("3.0"), FieldSpec.Integer("i")).Should().Be(3L);
        EngineCodec.Value(JsonNode.Parse("3.5"), null).Should().Be(3.5);
        EngineCodec.Value(JsonNode.Parse("false"), null).Should().Be(false);
        EngineCodec.Value(JsonNode.Parse("\"2026-01-01\""), FieldSpec.Keyword("k")).Should().Be("2026-01-01");
        EngineCodec.Value(null, null).Should().BeNull();
        EngineCodec.ToFilterValue(1L).Should().Be((PrismRag.Abstractions.Search.FilterValue)1L);
        EngineCodec.ToFilterValue(new object()).Should().BeNull();
        EngineCodec.ToFilterValue("a").Should().Be((PrismRag.Abstractions.Search.FilterValue)"a");
        EngineCodec.ToFilterValue(true).Should().Be((PrismRag.Abstractions.Search.FilterValue)true);
        EngineCodec.ToFilterValue(1.5).Should().Be((PrismRag.Abstractions.Search.FilterValue)1.5);
        EngineCodec.ToFilterValue(DateTimeOffset.UnixEpoch).Should().Be((PrismRag.Abstractions.Search.FilterValue)DateTimeOffset.UnixEpoch);
        EngineCodec.TryInstant("12", out _).Should().BeFalse();
        EngineCodec.PlatformId(IndexFields.TenantId, Guid.Empty.ToString()).Should().Be(Guid.Empty.ToString(), "the tenant is an opaque string, kept as written");
        EngineCodec.PlatformId(IndexFields.DatasetId, Guid.Empty.ToString()).Should().Be(new DatasetId(Guid.Empty).ToString());
        EngineCodec.PlatformId(IndexFields.DatasetId, "ds_x").Should().Be("ds_x");
        EngineCodec.LeafText(null).Should().BeEmpty();
        EngineCodec.LeafText(new Uri("https://x.org/")).Should().Be("https://x.org/");
    }

    [Fact]
    public void Elasticsearch_scores__are_turned_back_into_similarities()
    {
        var dialect = new ElasticsearchDialect(new ElasticsearchSearchOptions { NumCandidates = 50, Shards = 2, Replicas = 0 });
        var body = new JsonObject();
        dialect.AddNearestNeighbours(body, "vector", new float[] { 1, 0 }, 64, new JsonObject());

        dialect.Similarity(0.8, VectorMetric.Cosine).Should().BeApproximately(0.6, 1e-9);
        dialect.Similarity(1.5, VectorMetric.DotProduct).Should().BeApproximately(0.5, 1e-9);
        dialect.Similarity(2.0 / 3, VectorMetric.DotProduct).Should().BeApproximately(-0.5, 1e-9);
        dialect.Similarity(1.0 / 26, VectorMetric.Euclidean).Should().BeApproximately(-5, 1e-9);
        body["knn"]!["num_candidates"]!.GetValue<int>().Should().Be(64);
        dialect.IndexSettings()["number_of_shards"]!.GetValue<int>().Should().Be(2);
        dialect.VectorMapping(FieldSpec.DenseVector("v", 2, VectorMetric.DotProduct))["similarity"]!.GetValue<string>().Should().Be("max_inner_product");
        dialect.VectorMapping(FieldSpec.DenseVector("v", 2, VectorMetric.Euclidean))["similarity"]!.GetValue<string>().Should().Be("l2_norm");
    }

    [Fact]
    public void The_fusion_and_the_rank_features__follow_the_platforms_definitions()
    {
        static SearchHit Hit(string id, double score, IReadOnlyDictionary<string, object?>? fields = null) =>
            new(new IndexRecord { Id = id, Workspace = TenantId.New(), Dataset = DatasetId.New(), Fields = fields ?? new Dictionary<string, object?>() }, score);

        var weighted = EngineSearchIndex.Fuse([Hit("a", 2), Hit("b", 1)], [Hit("b", 0.5), Hit("c", 0.5)], FusionSpec.WeightedSum(0.7, 0.3));
        var reciprocal = EngineSearchIndex.Fuse([Hit("a", 2)], [], FusionSpec.ReciprocalRank(1));
        var boost = EngineSearchIndex.Boost(
            Hit("a", 0, new Dictionary<string, object?> { [IndexFields.Priority] = 2L, [IndexFields.TagFeatures] = new Dictionary<string, object?> { ["x"] = 0.5, ["y"] = 2 } }).Record,
            new RankFeatures { PriorityWeight = 3, TagWeights = new Dictionary<string, double> { ["x"] = 4, ["y"] = 1, ["z"] = 9 } });

        weighted.Single(hit => hit.Record.Id == "a").Score.Should().BeApproximately(0.7, 1e-12);
        weighted.Single(hit => hit.Record.Id == "b").Score.Should().BeApproximately(0.3, 1e-12);
        weighted.Single(hit => hit.Record.Id == "c").Score.Should().BeApproximately(0.3, 1e-12);
        reciprocal.Single().Score.Should().BeApproximately(0.5, 1e-12);
        boost.Should().BeApproximately(6 + 2 + 2, 1e-12);
    }

    [Fact]
    public void The_options__refuse_a_language_without_an_analyser()
    {
        var options = new ElasticsearchSearchOptions();
        options.Languages.Add("xx");

        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true).Should().BeFalse();
        results.Should().ContainSingle().Which.ErrorMessage.Should().Contain("'xx'");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.GatewayTimeout, typeof(TimeoutPortException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(PermanentPortException))]
    [InlineData(HttpStatusCode.NotFound, typeof(PermanentPortException))]
    public async Task A_refused_call__says_what_its_failure_means(HttpStatusCode status, Type expected)
    {
        var (transport, _) = Transport(_ => new HttpResponseMessage(status) { Content = new StringContent("""{"error":{"type":"x_exception","reason":"why"}}""") });

        var failure = await FluentActions.Awaiting(() => transport.SendAsync(HttpMethod.Get, "x", null, TestContext.Current.CancellationToken)).Should().ThrowAsync<PortException>();

        failure.Which.Should().BeOfType(expected);
        failure.Which.Message.Should().Contain("x_exception: why");
    }

    [Fact]
    public async Task The_transport__authenticates_reads_a_missing_answer_and_reports_an_unreachable_or_slow_engine()
    {
        var password = Path.GetTempFileName();
        var secret = string.Concat(Enumerable.Repeat("pw", 3)) + "-for-tests";
        await File.WriteAllTextAsync(password, $" {secret} \n", TestContext.Current.CancellationToken);
        try
        {
            HttpRequestMessage? seen = null;
            var (transport, _) = Transport(request =>
            {
                seen = request;
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not json") };
            }, options => { options.Username = "elastic"; options.PasswordFile = password; });

            (await transport.SendAsync(HttpMethod.Get, "x", null, TestContext.Current.CancellationToken, missingIsNull: true)).Should().BeNull();
            seen!.Headers.Authorization!.Scheme.Should().Be("Basic");
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(seen.Headers.Authorization.Parameter!)).Should().Be($"elastic:{secret}");
        }
        finally
        {
            File.Delete(password);
        }

        var (unreachable, _) = Transport(_ => throw new HttpRequestException("refused"));
        await FluentActions.Awaiting(() => unreachable.SendAsync(HttpMethod.Get, "x", null, TestContext.Current.CancellationToken)).Should().ThrowAsync<TransientPortException>();
        var (slow, _) = Transport(_ => throw new TaskCanceledException("slow"));
        await FluentActions.Awaiting(() => slow.SendAsync(HttpMethod.Get, "x", null, TestContext.Current.CancellationToken)).Should().ThrowAsync<TimeoutPortException>();
        var (empty, _) = Transport(_ => new HttpResponseMessage(HttpStatusCode.OK));
        (await empty.SendAsync(HttpMethod.Get, "x", null, TestContext.Current.CancellationToken)).Should().BeNull();
        EngineTransport.Reason(new string('x', 600)).Should().HaveLength(500);
        EngineTransport.Reason("""{"error":"plain"}""").Should().Be("plain");
    }

    private static string Json(PortFilter filter) => new EngineFilterTranslator(_layout, _languages).Translate(filter).ToJsonString();

    private static (EngineTransport Transport, ServiceProvider Services) Transport(Func<HttpRequestMessage, HttpResponseMessage> answer, Action<ElasticsearchSearchOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("test").ConfigurePrimaryHttpMessageHandler(() => new Handler(answer));
        var provider = services.BuildServiceProvider();
        var options = new ElasticsearchSearchOptions { Endpoint = new Uri("http://engine.test:9200") };
        configure?.Invoke(options);
        return (new EngineTransport(provider.GetRequiredService<IHttpClientFactory>(), "test", options, "Elasticsearch"), provider);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }
}
