using System.ComponentModel.DataAnnotations;
using CommunityToolkit.VectorData.InMemory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.VectorData.Tests;

/// <summary>The payload codec: every kind of value reads back as the kind it was written as.</summary>
[Trait("Category", "Unit")]
public sealed class PayloadCodecTests
{
    [Fact]
    public void A_record__reads_back_with_its_scope_and_every_value_typed_as_it_was_written()
    {
        var instant = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2));
        var record = new IndexRecord
        {
            Id = "r1",
            Workspace = WorkspaceId.New(),
            Dataset = DatasetId.New(),
            Document = DocumentId.New(),
            Generation = 3,
            Fields = new Dictionary<string, object?>
            {
                ["text"] = "café 太陽",
                ["whole"] = 2,
                ["fraction"] = 2.0,
                ["single"] = 1.5f,
                ["truth"] = true,
                ["nothing"] = null,
                ["when"] = instant,
                ["moment"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
                ["tags"] = new[] { "a", "b" },
                ["pages"] = new[] { 4, 5 },
                ["mixed"] = new object[] { "a", 1L },
                ["empty"] = Array.Empty<int>(),
                ["map"] = new Dictionary<string, object?> { ["author"] = "ada", ["at"] = instant, ["n"] = 1 },
                ["guid"] = Guid.Empty,
                ["large"] = ulong.MaxValue,
                [IndexFields.Id] = "ignored",
            },
        };

        var back = PayloadCodec.Decode(PayloadCodec.Encode(record), new float[] { 1, 2 });

        back.Id.Should().Be("r1");
        back.Workspace.Should().Be(record.Workspace);
        back.Dataset.Should().Be(record.Dataset);
        back.Document.Should().Be(record.Document);
        back.Generation.Should().Be(3);
        back.Vector.ToArray().Should().Equal(1f, 2f);
        back.Fields["text"].Should().Be("café 太陽");
        back.Fields["whole"].Should().Be(2L);
        back.Fields["fraction"].Should().Be(2.0);
        back.Fields["single"].Should().Be(1.5);
        back.Fields["truth"].Should().Be(true);
        back.Fields["nothing"].Should().BeNull();
        back.Fields["when"].Should().Be(instant);
        back.Fields["moment"].Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        back.Fields["tags"].Should().BeEquivalentTo(new[] { "a", "b" });
        back.Fields["pages"].Should().BeEquivalentTo(new[] { 4L, 5L });
        back.Fields["mixed"].Should().BeEquivalentTo(new object[] { "a", 1L });
        back.Fields["empty"].Should().BeEquivalentTo(Array.Empty<string>());
        back.Fields["map"].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Which["at"].Should().Be(instant);
        back.Fields["guid"].Should().Be(Guid.Empty.ToString());
        back.Fields["large"].Should().BeOfType<double>();
        back.Fields.Should().NotContainKey(IndexFields.Id, "the scope fields are the record's own properties");
    }

    [Fact]
    public void A_number_JSON_cannot_hold__is_refused_and_a_foreign_payload_cannot_be_read()
    {
        var record = new IndexRecord { Id = "r", Workspace = WorkspaceId.New(), Dataset = DatasetId.New(), Fields = new Dictionary<string, object?> { ["x"] = double.NaN } };

        FluentActions.Invoking(() => PayloadCodec.Encode(record)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => PayloadCodec.Decode("{\"id\":\"x\"}", default)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => PayloadCodec.Decode("not json", default)).Should().Throw<PermanentPortException>();
    }
}

/// <summary>The filter the bridge applies to what the connector returns.</summary>
[Trait("Category", "Unit")]
public sealed class RecordMatcherTests
{
    private static readonly DocumentId _document = DocumentId.New();

    private static readonly IndexRecord _record = new()
    {
        Id = "r1",
        Workspace = WorkspaceId.New(),
        Dataset = DatasetId.New(),
        Document = _document,
        Generation = 2,
        Fields = new Dictionary<string, object?>
        {
            ["kind"] = "table",
            ["ordinal"] = 3L,
            ["score"] = 0.5,
            ["available"] = true,
            ["tags"] = new[] { "solar", "wind" },
            ["updated_at"] = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            ["metadata"] = new Dictionary<string, object?> { ["author"] = "ada", ["year"] = 1843L },
        },
    };

    public static TheoryData<string, Filter, bool> Cases => new()
    {
        { "eq", Filter.Eq("kind", "table"), true },
        { "eq other", Filter.Eq("kind", "chunk"), false },
        { "eq null of a missing field", Filter.Eq("missing", FilterValue.Null), true },
        { "eq null of a present field", Filter.Eq("kind", FilterValue.Null), false },
        { "eq in array", Filter.Eq("tags", "wind"), true },
        { "eq number across kinds", Filter.Eq("ordinal", 3.0), true },
        { "eq nested", Filter.Eq("metadata.author", "ada"), true },
        { "eq nested missing", Filter.Eq("metadata.title", "x"), false },
        { "eq id", Filter.Eq(IndexFields.Id, "r1"), true },
        { "eq generation", Filter.Eq(IndexFields.Generation, 2), true },
        { "eq document as a plain uuid", Filter.Eq(IndexFields.DocumentId, _document.Value.ToString()), true },
        { "eq a text that is not an id", Filter.Eq(IndexFields.DocumentId, "doc_nothing"), false },
        { "in", Filter.In("kind", "chunk", "table"), true },
        { "in nothing", Filter.In("kind"), false },
        { "range", Filter.Range("ordinal", 1, 3), true },
        { "range exclusive", Filter.Range("ordinal", 1, 3, includeTo: false), false },
        { "range from exclusive", Filter.Range("ordinal", 3, includeFrom: false), false },
        { "range of dates", Filter.Range("updated_at", from: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), true },
        { "range of incomparable kinds", Filter.Range("kind", 1), false },
        { "range of a fraction", Filter.Range("score", to: 0.5), true },
        { "range of truth values", Filter.Range("available", from: false), true },
        { "contains", Filter.Contains("kind", "abl"), true },
        { "starts with", Filter.StartsWith("kind", "tab"), true },
        { "ends with", Filter.EndsWith("kind", "ble"), true },
        { "ends with, case counts", Filter.EndsWith("kind", "BLE"), false },
        { "exists", Filter.Exists("tags"), true },
        { "exists missing", Filter.Exists("image_ref"), false },
        { "not", Filter.Not(Filter.Eq("kind", "table")), false },
        { "and", Filter.Eq("kind", "table").AndAlso(Filter.Eq("tags", "solar")), true },
        { "or", Filter.Eq("kind", "chunk").OrElse(Filter.Eq("tags", "solar")), true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_operator__decides_as_the_portable_filter_says(string name, Filter filter, bool expected) =>
        RecordMatcher.Matches(filter, _record).Should().Be(expected, name);

    [Fact]
    public void No_filter__passes_every_record_and_a_facet_value_is_typed()
    {
        RecordMatcher.Matches(null, _record).Should().BeTrue();
        RecordMatcher.ToFilterValue(1.5).Should().Be((FilterValue)1.5);
        RecordMatcher.ToFilterValue(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))!.Value.Kind.Should().Be(FilterValueKind.DateTime);
        RecordMatcher.ToFilterValue(new object()).Should().BeNull();
        RecordMatcher.Compare(1, 2m).Should().BeNegative();
        RecordMatcher.Compare(1f, 1).Should().Be(0);
    }
}

/// <summary>What the bridge refuses, and how it measures similarity.</summary>
[Trait("Category", "Unit")]
public sealed class VectorDataStoreTests : IDisposable
{
    private static readonly CollectionName _name = new("bridge_d2");

    private readonly InMemoryVectorStore _store = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _store.Dispose();

    [Fact]
    public async Task A_collection_without_exactly_one_dense_vector_or_with_a_sparse_one__is_refused()
    {
        using var provider = Provider();

        await FluentActions.Awaiting(() => provider.EnsureCollectionAsync(new CollectionSpec(_name, [FieldSpec.Keyword("kind")]), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => provider.EnsureCollectionAsync(new CollectionSpec(_name, [FieldSpec.DenseVector("vector", 2), FieldSpec.SparseVector("sparse")]), Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task A_collection_that_was_not_ensured__is_refused_and_one_whose_name_says_no_width_cannot_be_used()
    {
        using var provider = Provider();

        await FluentActions.Awaiting(() => provider.GetIndex(_name).GetAsync(Scope(), "a", FieldSelection.Default, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => provider.GetStatsAsync(_name, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        FluentActions.Invoking(() => provider.Shape(new CollectionName("plain"))).Should().Throw<PermanentPortException>();
        provider.Shape(new CollectionName("chunks_d1024")).Should().Be((1024, VectorMetric.Cosine));
    }

    [Fact]
    public async Task A_search_the_bridge_cannot_answer__is_refused_before_the_connector_is_asked()
    {
        using var provider = await EnsuredAsync();
        var index = provider.GetIndex(_name);
        var scope = Scope();
        var dense = new DenseQuery(new float[] { 1, 0 });

        await Refused(new SearchRequest(scope) { Lexical = new LexicalQuery { RawText = "solar" } });
        await Refused(new SearchRequest(scope) { Dense = dense, Highlight = new HighlightSpec() });
        await Refused(new SearchRequest(scope) { Regex = new RegexQuery("x") });
        await Refused(new SearchRequest(scope) { Sparse = new SparseQuery(new SparseVector(new int[] { 1 }, new float[] { 1 })) });
        await Refused(new SearchRequest(scope) { Dense = dense with { Field = "other" } });
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0 }) }, Cancellation)).Should().ThrowAsync<PermanentPortException>();

        async Task Refused(SearchRequest request) =>
            await FluentActions.Awaiting(() => index.SearchAsync(request, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task A_record_the_collection_cannot_hold__and_a_patch_of_a_fixed_field__are_refused()
    {
        using var provider = await EnsuredAsync();
        var index = provider.GetIndex(_name);
        var scope = Scope();

        await FluentActions.Awaiting(() => index.UpsertAsync([new IndexRecord { Id = "a", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Vector = new float[] { 1, 2, 3 } }], Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.UpsertAsync([new IndexRecord { Id = string.Empty, Workspace = scope.Workspace, Dataset = scope.Datasets[0] }], Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.PatchAsync(scope, Filter.Exists("kind"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.DatasetId] = "x" }), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        await index.UpsertAsync([], Cancellation);
    }

    [Fact]
    public async Task A_record_without_a_vector__is_kept_and_read_but_never_found_by_a_dense_search()
    {
        using var provider = await EnsuredAsync();
        var index = provider.GetIndex(_name);
        var scope = Scope();
        await index.UpsertAsync([new IndexRecord { Id = "a", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Fields = new Dictionary<string, object?> { ["kind"] = "chunk" } }], Cancellation);

        (await index.GetAsync(scope, "a", FieldSelection.All, Cancellation))!.Vector.IsEmpty.Should().BeTrue();
        (await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }) }, Cancellation)).Hits.Should().BeEmpty();
        (await provider.GetStatsAsync(_name, Cancellation)).RecordCount.Should().Be(1);
    }

    [Fact]
    public async Task A_scope_larger_than_the_bound__is_refused_for_an_ordered_scan_a_count_and_a_patch()
    {
        using var provider = await EnsuredAsync(new VectorDataSearchOptions { MaximumScopeRead = 2, ReadBatch = 1 });
        var index = provider.GetIndex(_name);
        var scope = Scope();
        await index.UpsertAsync([.. Enumerable.Range(0, 3).Select(number => new IndexRecord { Id = $"r{number}", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Vector = new float[] { 1, number } })], Cancellation);

        await FluentActions.Awaiting(() => index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Id)] }, Cancellation).ToListAsync(Cancellation).AsTask())
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.FacetAsync(new FacetRequest(scope, IndexFields.Id), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.PatchAsync(scope, Filter.Exists(IndexFields.Id), new RecordPatch(new Dictionary<string, object?> { ["kind"] = "x" }), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        (await index.ScanAsync(new ScanRequest(scope) { Limit = 0 }, Cancellation).ToListAsync(Cancellation)).Should().BeEmpty();
        (await index.ScanAsync(new ScanRequest(scope) { Limit = 2 }, Cancellation).ToListAsync(Cancellation)).Should().HaveCount(2);
        (await index.FacetAsync(new FacetRequest(scope, IndexFields.Id) { MaximumBuckets = 0 }, Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_filter_that_keeps_few_neighbours__asks_the_connector_for_more_until_enough_pass()
    {
        using var provider = await EnsuredAsync();
        var index = provider.GetIndex(_name);
        var scope = Scope();

        // Forty records nearer the query than the one the filter keeps: the first round of K + 32 neighbours misses it.
        await index.UpsertAsync(
            [
                .. Enumerable.Range(0, 40).Select(number => new IndexRecord { Id = $"n{number:D2}", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Fields = new Dictionary<string, object?> { ["kind"] = "near" }, Vector = new float[] { 1, number / 1000f } }),
                new IndexRecord { Id = "far", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Fields = new Dictionary<string, object?> { ["kind"] = "far" }, Vector = new float[] { 0, 1 } },
            ],
            Cancellation);

        var found = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }, K: 1), Filter = Filter.Eq("kind", "far") }, Cancellation);
        var floored = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }, K: 5, MinimumSimilarity: 0.5), Fields = FieldSelection.All }, Cancellation);

        found.Hits.Should().ContainSingle().Which.Record.Id.Should().Be("far");
        found.Hits[0].Record.Vector.IsEmpty.Should().BeTrue("vectors are returned only when asked for");
        floored.Hits.Should().HaveCount(5).And.OnlyContain(hit => hit.Score >= 0.5 && !hit.Record.Vector.IsEmpty);
    }

    [Fact]
    public async Task The_collection__is_dropped_and_can_be_ensured_again()
    {
        using var provider = await EnsuredAsync();

        await provider.DropCollectionAsync(_name, Cancellation);
        await FluentActions.Awaiting(() => provider.GetStatsAsync(_name, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await provider.EnsureCollectionAsync(Spec(), Cancellation);
        (await provider.GetStatsAsync(_name, Cancellation)).RecordCount.Should().Be(0);
    }

    [Theory]
    [InlineData(VectorMetric.Cosine, 0.6)]
    [InlineData(VectorMetric.DotProduct, 9.0)]
    [InlineData(VectorMetric.Euclidean, -4.0)]
    public void Similarity__is_the_metric_the_port_reports(VectorMetric metric, double expected) =>
        VectorDataSearchIndex.Similarity([3, 0], [3, 4], metric).Should().BeApproximately(expected, 1e-9);

    [Fact]
    public void Similarity__of_vectors_of_other_widths_or_of_nothing__finds_nothing()
    {
        VectorDataSearchIndex.Similarity([1, 0], [1, 0, 0], VectorMetric.Cosine).Should().Be(double.NegativeInfinity);
        VectorDataSearchIndex.Similarity([0, 0], [1, 0], VectorMetric.Cosine).Should().Be(0);
    }

    [Fact]
    public async Task A_dot_product_collection__finds_by_the_dot_product()
    {
        using var provider = Provider();
        var name = new CollectionName("dot_d2");
        await provider.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.DenseVector(IndexFields.Vector, 2, VectorMetric.DotProduct)]), Cancellation);
        var scope = Scope();
        await provider.GetIndex(name).UpsertAsync([new IndexRecord { Id = "a", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Vector = new float[] { 2, 0 } }], Cancellation);

        var hit = (await provider.GetIndex(name).SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 3, 0 }) }, Cancellation)).Hits.Single();

        hit.Score.Should().BeApproximately(6, 1e-6);
    }

    private static IndexScope Scope() => new(WorkspaceId.New(), DatasetId.New());

    private static CollectionSpec Spec() => new(_name, [FieldSpec.Keyword("kind"), FieldSpec.DenseVector(IndexFields.Vector, 2)]);

    private VectorDataSearchIndexProvider Provider(VectorDataSearchOptions? options = null) => new(options ?? new VectorDataSearchOptions(), _store, SearchCapabilities.None);

    private async Task<VectorDataSearchIndexProvider> EnsuredAsync(VectorDataSearchOptions? options = null)
    {
        var provider = Provider(options);
        await provider.EnsureCollectionAsync(Spec(), Cancellation);
        return provider;
    }
}

/// <summary>The plugin as a host loads it: the store under its key on the connector the options name, its health check and its manifest.</summary>
[Trait("Category", "Unit")]
public sealed class VectorDataPluginTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plugin__registers_the_store_on_the_in_memory_connector_with_a_health_check()
    {
        await using var provider = Services(new Dictionary<string, string?> { ["Prism:Rag:Plugins:Catalogue:search.vectordata:Connector"] = "InMemory" }).BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        var health = provider.GetRequiredService<VectorDataHealthCheck>();
        var manifest = new SearchVectorDataPlugin().Manifest;

        store.Should().BeOfType<VectorDataSearchIndexProvider>().Which.Key.Should().Be("vectordata");
        store.Capabilities.Should().Be(VectorDataSearchIndexProvider.AllCapabilities);
        provider.GetRequiredService<VectorDataStore>().Store.Should().BeOfType<InMemoryVectorStore>();
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        manifest.Id.Should().Be("search.vectordata");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<VectorDataSearchOptions>();
        manifest.License.Should().Be("MIT");
    }

    [Fact]
    public async Task The_service_connector__is_the_vector_store_the_deployment_registered_and_is_not_disposed_by_the_plugin()
    {
        using var mine = new InMemoryVectorStore();
        var services = Services(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Catalogue:search.vectordata:Connector"] = "Service",
            ["Prism:Rag:Plugins:Catalogue:search.vectordata:ServiceKey"] = "mine",
        });
        services.AddKeyedSingleton<VectorStore>("mine", mine);
        await using (var provider = services.BuildServiceProvider())
        {
            provider.GetRequiredService<VectorDataStore>().Store.Should().BeSameAs(mine);
        }

        await foreach (var _ in mine.ListCollectionNamesAsync(Cancellation))
        {
        }
    }

    [Fact]
    public async Task A_connector_that_cannot_be_reached__is_reported_with_the_registration_s_failure_status()
    {
        var options = new VectorDataSearchOptions { Connector = VectorDataConnector.Postgres, ConnectionString = "Host=127.0.0.1;Port=9;Timeout=1;Username=nobody;Database=none" };
        using var store = new VectorDataStore(options, new ServiceCollection().BuildServiceProvider());
        var check = new VectorDataHealthCheck(store);

        var result = await check.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("v", check, HealthStatus.Degraded, null) }, Cancellation);

        result.Status.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    public void The_options__need_a_connection_string_for_the_pgvector_connector()
    {
        var options = new VectorDataSearchOptions { Connector = VectorDataConnector.Postgres };

        options.Validate(new ValidationContext(options)).Should().ContainSingle().Which.MemberNames.Should().Equal(nameof(VectorDataSearchOptions.ConnectionString));
        new VectorDataSearchOptions().Validate(new ValidationContext(options)).Should().BeEmpty();
    }

    private static ServiceCollection Services(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        settings["Prism:Rag:Plugins:Load:Enabled:0"] = SearchVectorDataPlugin.PluginId;
        settings["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchVectorDataPlugin.ProviderKey;
        services.AddPrismRagPlugins(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new Environment(), PluginCatalog.FromAssemblies(typeof(SearchVectorDataPlugin).Assembly));
        return services;
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.VectorData.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
