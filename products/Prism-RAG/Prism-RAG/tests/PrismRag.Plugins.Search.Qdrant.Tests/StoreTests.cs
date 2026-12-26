using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel.Ids;
using PortFilter = PrismRag.Abstractions.Search.Filter;

namespace PrismRag.Plugins.Search.Qdrant.Tests;

/// <summary>What the store does beyond the kit: the paths of the filters Qdrant cannot run, the refusals, and the collections.</summary>
[Trait("Category", "Integration")]
public sealed class QdrantStoreTests : IAsyncLifetime
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private QdrantSearchIndexProvider _store = null!;

    public async ValueTask InitializeAsync() => _store = await QdrantServer.CreateAsync(configure: options => options.MaximumOrderedScan = 5);

    public ValueTask DisposeAsync()
    {
        _store.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_filter_Qdrant_cannot_run__deletes_patches_scans_and_searches_exactly_what_it_selects()
    {
        var (index, scope) = await SeedAsync();
        var suffix = PortFilter.EndsWith(IndexFields.SourceUrl, "/r1.html");

        var scanned = await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Filter = PortFilter.EndsWith(IndexFields.SourceUrl, "1.html") }, Cancellation));
        var dense = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0 }, K: 2), Filter = PortFilter.EndsWith(IndexFields.SourceUrl, "1.html") }, Cancellation);
        var lexical = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")] }, Filter = PortFilter.Range(IndexFields.Kind, "a", "chunl") }, Cancellation);
        var patched = await index.PatchAsync(scope, suffix, new RecordPatch(new Dictionary<string, object?> { [IndexFields.Kind] = "table" }), Cancellation);
        var facets = await index.FacetAsync(new FacetRequest(scope, IndexFields.Kind) { Filter = PortFilter.EndsWith(IndexFields.SourceUrl, ".html") }, Cancellation);
        var deleted = await index.DeleteAsync(scope, suffix, Cancellation);

        scanned.Should().BeEquivalentTo("r1", "r11");
        dense.Hits.Select(hit => hit.Record.Id).Should().Equal("r1", "r11");
        lexical.Hits.Should().OnlyContain(hit => (string)hit.Record.Fields[IndexFields.Kind]! == "chunk").And.HaveCount(12);
        patched.Should().Be(1);
        facets.Should().Contain(new FacetBucket("table", 1)).And.Contain(new FacetBucket("chunk", 11));
        deleted.Should().Be(1);
        (await index.GetAsync(scope, "r1", FieldSelection.Default, Cancellation)).Should().BeNull();
    }

    // The recall step's request (every field with the vectors, 1,024 candidates a leg, a share of the terms to match) over
    // 2,500 records of 1,024 dimensions.
    [Fact]
    public async Task A_search_of_1024_candidates_a_leg_with_the_vectors__returns_the_page_with_its_vectors()
    {
        var name = new CollectionName($"qt_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Text(IndexFields.Text), FieldSpec.Keyword(IndexFields.Language), FieldSpec.DenseVector(IndexFields.Vector, 1_024)]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        float[] Vector(int number)
        {
            var vector = Enumerable.Range(0, 1_024).Select(position => MathF.Sin((number * 31) + position)).ToArray();
            var norm = MathF.Sqrt(vector.Sum(value => value * value));
            return [.. vector.Select(value => value / norm)];
        }

        foreach (var batch in Enumerable.Range(0, 2_500).Chunk(500))
        {
            await index.UpsertAsync([.. batch.Select(number => new IndexRecord
            {
                Id = $"v{number:D4}",
                Workspace = scope.Workspace,
                Dataset = scope.Datasets[0],
                Fields = new Dictionary<string, object?> { [IndexFields.Text] = $"solar panel report {number} " + string.Join(' ', Enumerable.Repeat("grid tariff inverter", 40)), [IndexFields.Language] = "en" },
                Vector = Vector(number),
            })], Cancellation);
        }

        var response = await index.SearchAsync(
            new SearchRequest(scope)
            {
                Lexical = new LexicalQuery { Terms = [new("solar"), new("panel"), new("wind")], MinimumShouldMatch = 0.3, K = 1_024 },
                Dense = new DenseQuery(Vector(7), K: 1_024),
                Fields = FieldSelection.All,
                Limit = 64,
            },
            Cancellation);

        response.Hits.Should().HaveCount(64);
        response.Hits.Should().OnlyContain(hit => hit.Record.Vector.Length == 1_024 && hit.Record.Fields.ContainsKey(IndexFields.Text));
        var first = response.Hits[0].Record;
        first.Vector.ToArray().Should().BeEquivalentTo(Vector(int.Parse(first.Id[1..], System.Globalization.CultureInfo.InvariantCulture)), options => options.WithStrictOrdering().Using<float>(context => context.Subject.Should().BeApproximately(context.Expectation, 1e-5f)).WhenTypeIs<float>(), "a record comes back with its own vector");
    }

    // WP-10.4's scale run had Qdrant searches refused in its largest workspaces as larger than the gRPC client's message
    // limit (32 MiB as the Qdrant client sets it): each leg read its 1,024 candidates with their vectors and payloads.
    // Records of 1,024 dimensions and about 30 KB of text make one such leg's answer some 36 MB.
    [Fact]
    public async Task A_search_whose_candidates_with_their_vectors_exceed_a_grpc_message__answers_its_page_and_the_largest_page()
    {
        var (index, scope) = await LargeRecordsAsync(1_200);
        var request = new SearchRequest(scope)
        {
            Lexical = new LexicalQuery { Terms = [new("solar"), new("panel"), new("wind")], MinimumShouldMatch = 0.3, K = 1_024 },
            Dense = new DenseQuery(LargeVector(7), K: 1_024),
            Fields = FieldSelection.All,
            Limit = 64,
        };

        var page = await index.SearchAsync(request, Cancellation);
        var largest = await index.SearchAsync(request with { Limit = SearchRequest.MaximumLimit }, Cancellation);
        var withoutVectors = await index.SearchAsync(request with { Fields = FieldSelection.Default, Limit = SearchRequest.MaximumLimit }, Cancellation);

        page.Hits.Should().HaveCount(64).And.OnlyContain(hit => hit.Record.Vector.Length == 1_024 && hit.Record.Fields.ContainsKey(IndexFields.Text));
        largest.Hits.Should().HaveCount(SearchRequest.MaximumLimit).And.OnlyContain(hit => hit.Record.Vector.Length == 1_024);
        largest.Hits.Take(64).Select(hit => hit.Record.Id).Should().Equal(page.Hits.Select(hit => hit.Record.Id), "the page is the head of the larger one");
        withoutVectors.Hits.Select(hit => hit.Record.Id).Should().Equal(largest.Hits.Select(hit => hit.Record.Id));
        withoutVectors.Hits.Should().OnlyContain(hit => hit.Record.Vector.IsEmpty, "vectors are read only when asked for");
        foreach (var hit in largest.Hits.Where((_, position) => position % 97 == 0))
        {
            hit.Record.Vector.ToArray().Should().Equal(LargeVector(int.Parse(hit.Record.Id[1..], System.Globalization.CultureInfo.InvariantCulture)), "a record comes back with its own vector");
        }
    }

    [Fact]
    public async Task A_patch_of_other_fields__changes_the_payload_in_place__and_one_that_selects_nothing_changes_nothing()
    {
        var (index, scope) = await SeedAsync();

        var patched = await index.PatchAsync(scope, PortFilter.In(IndexFields.Id, "r3", "r4"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = false, [IndexFields.IsManual] = true }, [IndexFields.SourceUrl]), Cancellation);
        var removedOnly = await index.PatchAsync(scope, PortFilter.Eq(IndexFields.Id, "r5"), new RecordPatch(remove: [IndexFields.Title]), Cancellation);
        var none = await index.PatchAsync(scope, PortFilter.Eq(IndexFields.Id, "missing"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.IsManual] = true }), Cancellation);
        var found = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")] } }, Cancellation);
        var r3 = await index.GetAsync(scope, "r3", FieldSelection.Default, Cancellation);

        patched.Should().Be(2);
        removedOnly.Should().Be(1);
        none.Should().Be(0);
        found.Hits.Select(hit => hit.Record.Id).Should().HaveCount(10).And.NotContain(["r3", "r4"]);
        r3!.Fields[IndexFields.IsManual].Should().Be(true);
        r3.Fields.Should().NotContainKey(IndexFields.SourceUrl).And.ContainKey(IndexFields.Text);
        (await index.GetAsync(scope, "r5", FieldSelection.Default, Cancellation))!.Fields.Should().NotContainKey(IndexFields.Title);
    }

    [Fact]
    public async Task A_patch_of_the_text_or_its_language__writes_the_record_again_so_that_search_finds_the_new_text()
    {
        var (index, scope) = await SeedAsync();

        var patched = await index.PatchAsync(scope, PortFilter.Eq(IndexFields.Id, "r2"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Text] = "turbines spin" }, [IndexFields.Title]), Cancellation);
        var found = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("turbine")] }, Fields = FieldSelection.All }, Cancellation);

        patched.Should().Be(1);
        var hit = found.Hits.Should().ContainSingle().Subject;
        hit.Record.Id.Should().Be("r2");
        hit.Record.Fields.Should().NotContainKey(IndexFields.Title);
        hit.Record.Vector.Length.Should().Be(3, "the vector is kept when the record is written again");
    }

    [Fact]
    public async Task The_lexical_leg__ranks_phrases_with_terms__needs_its_share_of_terms__and_finds_nothing_without_a_text_field()
    {
        var (index, scope) = await SeedAsync();

        var withPhrase = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")], Phrases = [new PhraseTerm(["solar", "panels"], Weight: 10)] } }, Cancellation);
        var unmatched = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("nowhere")], Phrases = [new PhraseTerm(["solar", "panels"])] } }, Cancellation);
        var stopWordsOnly = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("..."), new("solar")], MinimumShouldMatch = 1 } }, Cancellation);
        var keywordField = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")], Fields = [new FieldBoost(IndexFields.Kind)] } }, Cancellation);
        var blankPhrase = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Phrases = [new PhraseTerm(["solar", "..."])] } }, Cancellation);

        withPhrase.Hits[0].Record.Id.Should().Be("r0", "it holds the phrase, which counts ten times");
        withPhrase.Hits.Should().HaveCount(12);
        unmatched.Hits.Should().BeEmpty();
        stopWordsOnly.Hits.Should().BeEmpty("a term with no form cannot be matched, and every term is needed");
        keywordField.Hits.Should().BeEmpty();
        blankPhrase.Hits.Should().BeEmpty();
    }

    [Fact]
    public async Task A_Euclidean_collection__scores_a_neighbour_by_its_negated_distance()
    {
        var name = new CollectionName($"qt_euclid_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Keyword(IndexFields.Kind), FieldSpec.DenseVector(IndexFields.Vector, 2, VectorMetric.Euclidean)]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        await index.UpsertAsync([Record(scope, "near", [1, 0]), Record(scope, "far", [5, 0])], Cancellation);

        var all = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }, K: 5) }, Cancellation);
        var close = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }, K: 5, MinimumSimilarity: -1) }, Cancellation);

        all.Hits.Select(hit => hit.Record.Id).Should().Equal("near", "far");
        all.Hits[1].Score.Should().BeApproximately(-4, 1e-4);
        close.Hits.Select(hit => hit.Record.Id).Should().Equal("near");
        await _store.DropCollectionAsync(name, Cancellation);
        await _store.DropCollectionAsync(name, Cancellation);
    }

    [Fact]
    public async Task Facets_of_a_field_without_an_index__are_counted_from_the_records()
    {
        var (index, scope) = await SeedAsync();

        var authors = await index.FacetAsync(new FacetRequest(scope, "metadata.author"), Cancellation);
        var none = await index.FacetAsync(new FacetRequest(scope, IndexFields.Kind) { MaximumBuckets = 0 }, Cancellation);
        var ids = await index.FacetAsync(new FacetRequest(scope, IndexFields.Generation), Cancellation);

        authors.Should().Equal(new FacetBucket("ada", 6), new FacetBucket("grace", 6));
        none.Should().BeEmpty();
        ids.Should().Equal(new FacetBucket(1L, 12));
    }

    [Fact]
    public async Task What_the_store_cannot_do_or_was_not_asked_properly__is_refused()
    {
        var (index, scope) = await SeedAsync();
        var lexical = new LexicalQuery { Terms = [new("solar")] };

        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Regex = new RegexQuery("x") }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Lexical = lexical, Highlight = new HighlightSpec() }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Sparse = new SparseQuery(new SparseVector(new[] { 1 }, new[] { 1f })) }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0 }, Field: "other") }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }) }, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Lexical = lexical, Dense = new DenseQuery(new float[] { 1, 0, 0 }), Fusion = FusionSpec.Custom("mine") }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.UpsertAsync([Record(scope, "bad", [1, 0])], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.UpsertAsync([Record(scope, "", [1, 0, 0])], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.PatchAsync(scope, PortFilter.Exists(IndexFields.Kind), new RecordPatch(new Dictionary<string, object?> { [IndexFields.DatasetId] = "x" }), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => Ordered(index, scope)).Should().ThrowAsync<PermanentPortException>().WithMessage("*MaximumOrderedScan*");
        await index.UpsertAsync([], Cancellation);
        (await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Limit = 0 }, Cancellation))).Should().BeEmpty();
        (await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Limit = 2, BatchSize = 1 }, Cancellation))).Should().HaveCount(2);
        (await index.GetAsync(new IndexScope(scope.Workspace, DatasetId.New()), "r1", FieldSelection.Default, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task A_collection__must_exist__must_be_the_plugins__and_cannot_gain_a_vector()
    {
        var name = new CollectionName($"qt_layout_{Guid.CreateVersion7():N}"[..30]);
        var missing = new CollectionName($"qt_missing_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Keyword(IndexFields.Kind), FieldSpec.DenseVector(IndexFields.Vector, 2)]), Cancellation);
        await _store.Client.CreateCollectionAsync($"{name}_foreign", new global::Qdrant.Client.Grpc.VectorParams { Size = 2, Distance = global::Qdrant.Client.Grpc.Distance.Cosine }, cancellationToken: Cancellation);

        await FluentActions.Awaiting(() => _store.GetStatsAsync(missing, Cancellation)).Should().ThrowAsync<PermanentPortException>().WithMessage("*does not exist*");
        await FluentActions.Awaiting(() => _store.GetIndex(new CollectionName($"{name}_foreign")).GetAsync(new IndexScope(WorkspaceId.New(), DatasetId.New()), "x", FieldSelection.Default, Cancellation))
            .Should().ThrowAsync<PermanentPortException>().WithMessage("*not made by this plugin*");
        await FluentActions.Awaiting(() => _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.DenseVector("second", 2)]), Cancellation))
            .Should().ThrowAsync<PermanentPortException>().WithMessage("*vector field cannot be added*");
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Boolean(IndexFields.Available), FieldSpec.Float(IndexFields.Priority), FieldSpec.DateTime(IndexFields.UpdatedAt)]), Cancellation);
        (await _store.GetStatsAsync(name, Cancellation)).RecordCount.Should().Be(0);
        await _store.DropCollectionAsync(name, Cancellation);
        await _store.DropCollectionAsync(new CollectionName($"{name}_foreign"), Cancellation);
    }

    [Fact]
    public async Task The_plugin__registers_the_store_under_its_key_with_a_health_check_that_reaches_Qdrant()
    {
        var endpoint = await QdrantServer.EndpointAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SearchQdrantPlugin.PluginId,
            ["Prism:Rag:Plugins:Load:Enabled:1"] = "analysis.standard",
            ["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchQdrantPlugin.ProviderKey,
            ["Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint"] = endpoint.ToString(),
        }).Build();
        services.AddPrismRagPlugins(configuration, new Environment(), PluginCatalog.FromAssemblies(typeof(SearchQdrantPlugin).Assembly, typeof(Analysis.Standard.StandardTextAnalyzer).Assembly));
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        using var health = provider.GetRequiredService<QdrantHealthCheck>();
        var manifest = new SearchQdrantPlugin().Manifest;

        store.Should().BeOfType<QdrantSearchIndexProvider>().Which.Key.Should().Be("qdrant");
        store.Capabilities.Should().Be(QdrantSearchIndexProvider.AllCapabilities);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        using var unreachable = new QdrantHealthCheck(new QdrantSearchOptions { Endpoint = new Uri("http://127.0.0.1:9"), Timeout = TimeSpan.FromSeconds(2) });
        (await unreachable.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("q", unreachable, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        manifest.Id.Should().Be("search.qdrant");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<QdrantSearchOptions>();
        manifest.License.Should().Be("Apache-2.0");
    }

    private static float[] LargeVector(int number)
    {
        var vector = Enumerable.Range(0, 1_024).Select(position => MathF.Sin((number * 31) + position)).ToArray();
        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        return [.. vector.Select(value => value / norm)];
    }

    private async Task<(ISearchIndex Index, IndexScope Scope)> LargeRecordsAsync(int count)
    {
        var (index, scope, _) = await LargeRecordsWithNameAsync(count);
        return (index, scope);
    }

    // Records of 1,024 dimensions with about 30 KB of text each.
    private async Task<(ISearchIndex Index, IndexScope Scope, CollectionName Name)> LargeRecordsWithNameAsync(int count)
    {
        var name = new CollectionName($"qt_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Text(IndexFields.Text), FieldSpec.Keyword(IndexFields.Language), FieldSpec.DenseVector(IndexFields.Vector, 1_024)]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        foreach (var batch in Enumerable.Range(0, count).Chunk(100))
        {
            await index.UpsertAsync([.. batch.Select(number => new IndexRecord
            {
                Id = $"v{number:D4}",
                Workspace = scope.Workspace,
                Dataset = scope.Datasets[0],
                Fields = new Dictionary<string, object?> { [IndexFields.Text] = $"solar panel report {number} " + string.Join(' ', Enumerable.Repeat("grid tariff inverter battery storage", 800)), [IndexFields.Language] = "en" },
                Vector = LargeVector(number),
            })], Cancellation);
        }

        return (index, scope, name);
    }

    // D-R1-94: Qdrant plans a min_should through every combination of its conditions, and ran out of memory planning 9 of
    // a question's 30 terms. Past the bound the share is tested by the store; below it by Qdrant; both find the same.
    [Fact]
    public async Task A_share_of_many_terms__is_matched_without_qdrant_planning_every_combination__as_a_share_of_few_terms_is()
    {
        var name = new CollectionName($"qt_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name,
        [
            FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Keyword(IndexFields.Language),
            FieldSpec.Integer(IndexFields.Ordinal), FieldSpec.Keyword(IndexFields.SourceUrl), FieldSpec.Json(IndexFields.Metadata), FieldSpec.DenseVector(IndexFields.Vector, 3),
        ]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        var words = Enumerable.Range(0, 30).Select(number => $"zz{(char)('a' + (number / 26))}{(char)('a' + (number % 26))}").ToArray();
        await index.UpsertAsync(
        [
            Record(scope, "all", [1, 0, 0], string.Join(' ', words)),
            Record(scope, "nine", [1, 0, 0], string.Join(' ', words.Take(9))),
            Record(scope, "eight", [1, 0, 0], string.Join(' ', words.Take(8))),
            Record(scope, "one", [1, 0, 0], words[0]),
        ], Cancellation);

        var many = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [.. words.Select(word => new WeightedTerm(word))], MinimumShouldMatch = 0.3, K = 10 } }, Cancellation);
        var few = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [.. words.Take(10).Select(word => new WeightedTerm(word))], MinimumShouldMatch = 0.9, K = 10 } }, Cancellation);

        QdrantSearchIndex.Combinations(30, 9, QdrantSearchIndex.MaximumMinShouldCombinations).Should().BeGreaterThan(QdrantSearchIndex.MaximumMinShouldCombinations, "9 of 30 terms are past the bound");
        QdrantSearchIndex.Combinations(10, 9, QdrantSearchIndex.MaximumMinShouldCombinations).Should().Be(10, "9 of 10 terms are within it");
        many.Hits.Select(hit => hit.Record.Id).Should().BeEquivalentTo("all", "nine");
        few.Hits.Select(hit => hit.Record.Id).Should().BeEquivalentTo("all", "nine");
    }

    private static IndexRecord Record(IndexScope scope, string id, float[] vector, string text = "", int ordinal = 0) => new()
    {
        Id = id,
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Generation = 1,
        Fields = new Dictionary<string, object?>
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Text] = text,
            [IndexFields.Title] = "A title",
            [IndexFields.Language] = "en",
            [IndexFields.Ordinal] = ordinal,
            [IndexFields.SourceUrl] = $"https://example.org/{id}.html",
            [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = ordinal % 2 == 0 ? "ada" : "grace" },
        },
        Vector = vector,
    };

    private static async Task<List<string>> IdsAsync(IAsyncEnumerable<IndexRecord> records)
    {
        var ids = new List<string>();
        await foreach (var record in records)
        {
            ids.Add(record.Id);
        }

        return ids;
    }

    private static async Task Ordered(ISearchIndex index, IndexScope scope) =>
        await IdsAsync(index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Ordinal)] }, Cancellation));

    // Twelve records in a collection of their own: r0 holds the phrase "solar panels", the others "solar" alone.
    private async Task<(ISearchIndex Index, IndexScope Scope)> SeedAsync()
    {
        var name = new CollectionName($"qt_{Guid.CreateVersion7():N}"[..30]);
        await _store.EnsureCollectionAsync(new CollectionSpec(name,
        [
            FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Keyword(IndexFields.Language),
            FieldSpec.Integer(IndexFields.Ordinal), FieldSpec.Keyword(IndexFields.SourceUrl), FieldSpec.Json(IndexFields.Metadata), FieldSpec.DenseVector(IndexFields.Vector, 3),
        ]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        await index.UpsertAsync(
            [.. Enumerable.Range(0, 12).Select(number => Record(scope, $"r{number}", [1, number / 100f, 0], number == 0 ? "solar panels" : $"solar roof number {number} panels", number))],
            Cancellation);
        return (index, scope);
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.Qdrant.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
