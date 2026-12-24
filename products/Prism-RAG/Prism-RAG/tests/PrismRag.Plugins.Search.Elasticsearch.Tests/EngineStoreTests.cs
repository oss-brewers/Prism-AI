using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;
using PortFilter = PrismRag.Abstractions.Search.Filter;

namespace PrismRag.Plugins.Search.Engines.Tests;

/// <summary>
/// What the engine stores do beyond the kit, against a server: filters on paths into JSON fields, the patches that
/// rewrite records, the engine's own language analysis, the other vector metrics, the collections and the refusals.
/// One source, linked into the tests of both engine plugins; each derives it with its own server.
/// </summary>
public abstract class EngineStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private EngineSearchIndexProvider _store = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _store = await CreateAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>The store under test, on the shared server, with indexes under a prefix of its own.</summary>
    private protected abstract Task<EngineSearchIndexProvider> CreateAsync();

    [Fact]
    public async Task A_path_into_a_JSON_field__is_filtered_by_its_text_number_instant_and_presence()
    {
        var (index, scope) = await SeedAsync();

        async Task<List<string>> Ids(PortFilter filter) => await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Filter = filter }, Cancellation));

        (await Ids(PortFilter.Eq("metadata.author", "ada"))).Should().BeEquivalentTo("r0", "r2", "r4");
        (await Ids(PortFilter.Eq("metadata.year", 2021))).Should().Equal("r1");
        (await Ids(PortFilter.In("metadata.year", 2020, 2022))).Should().BeEquivalentTo("r0", "r2");
        (await Ids(PortFilter.Range("metadata.year", 2021, 2023, includeTo: false))).Should().BeEquivalentTo("r1", "r2");
        (await Ids(PortFilter.Range("metadata.published", from: _day.AddDays(3)))).Should().BeEquivalentTo("r3", "r4");
        (await Ids(PortFilter.Range("metadata.author", "b", "h"))).Should().BeEquivalentTo("r1", "r3");
        (await Ids(PortFilter.Eq("metadata.reviewed", true))).Should().Equal("r0");
        (await Ids(PortFilter.Eq("metadata.labels", "blue"))).Should().BeEquivalentTo("r1", "r3");
        (await Ids(PortFilter.Eq("metadata.source.kind", "web"))).Should().Equal("r4");
        (await Ids(PortFilter.Exists("metadata.source"))).Should().Equal("r4");
        (await Ids(PortFilter.Exists("metadata.reviewed").Negate())).Should().BeEquivalentTo("r1", "r2", "r3", "r4");
        (await Ids(PortFilter.StartsWith("metadata.author", "gr"))).Should().BeEquivalentTo("r1", "r3");
        (await Ids(PortFilter.Contains("metadata.author", "ac"))).Should().BeEquivalentTo("r1", "r3");
        (await Ids(PortFilter.EndsWith("metadata.author", "da"))).Should().BeEquivalentTo("r0", "r2", "r4");
        (await Ids(PortFilter.Exists(IndexFields.Metadata))).Should().HaveCount(5);
        (await Ids(PortFilter.Eq("unknown_field", "x"))).Should().BeEmpty();
        (await Ids(PortFilter.Eq(IndexFields.Title, PrismRag.Abstractions.Search.FilterValue.Null))).Should().BeEmpty("every record has a title");
        (await Ids(PortFilter.Range(IndexFields.UpdatedAt, _day.AddDays(1), _day.AddDays(2)))).Should().BeEquivalentTo("r1", "r2");
        (await Ids(PortFilter.And())).Should().HaveCount(5);
        (await Ids(PortFilter.Or())).Should().BeEmpty();
    }

    [Fact]
    public async Task A_patch_of_the_text_or_the_metadata__rewrites_the_records__and_any_other_is_made_in_place()
    {
        var (index, scope) = await SeedAsync();

        var text = await index.PatchAsync(scope, PortFilter.Eq(IndexFields.Id, "r1"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Text] = "wind turbines" }), Cancellation);
        var metadata = await index.PatchAsync(
            scope, PortFilter.Eq(IndexFields.Id, "r2"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Metadata] = JsonSerializer.SerializeToElement(new { author = "hopper", year = 1952 }) }), Cancellation);
        var plain = await index.PatchAsync(scope, PortFilter.In(IndexFields.Id, "r3", "r4"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Kind] = "table" }, [IndexFields.SourceUrl]), Cancellation);

        text.Should().Be(1);
        metadata.Should().Be(1);
        plain.Should().Be(2);
        Ids(await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("turbines")] } }, Cancellation)).Should().Equal("r1");
        Ids(await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")] } }, Cancellation)).Should().NotContain("r1");
        (await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Filter = PortFilter.Eq("metadata.author", "hopper") }, Cancellation))).Should().Equal("r2");
        (await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Filter = PortFilter.Eq(IndexFields.Kind, "table") }, Cancellation))).Should().BeEquivalentTo("r3", "r4");
        var patched = await index.GetAsync(scope, "r3", FieldSelection.Default, Cancellation);
        patched!.Fields.Should().NotContainKey(IndexFields.SourceUrl);
        patched.Fields[IndexFields.UpdatedAt].Should().Be(_day.AddDays(3));
        await FluentActions.Awaiting(() => index.PatchAsync(scope, PortFilter.Eq(IndexFields.Id, "r3"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.DatasetId] = "x" }), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Text__is_analysed_in_the_records_language__and_a_long_text_is_searched_and_present()
    {
        var (index, scope) = await SeedAsync();
        var longText = string.Join(' ', Enumerable.Repeat("filler", 2_000)) + " needle";
        await index.UpsertAsync(
            [
                Record(scope, "de1", [0, 1, 0], "Die Häuser am Fluss", 10, language: "de"),
                Record(scope, "en1", [0, 1, 0], "The houses by the river", 11, language: "en"),
                Record(scope, "long", [0, 1, 0], longText, 12, language: "xx"),
            ],
            Cancellation);

        var german = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("Haus")] } }, Cancellation);
        var english = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("house")] } }, Cancellation);
        var needle = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { RawText = "needle" } }, Cancellation);
        var present = await IdsAsync(index.ScanAsync(new ScanRequest(scope) { Filter = PortFilter.Exists(IndexFields.Text).AndAlso(PortFilter.Eq(IndexFields.Id, "long")) }, Cancellation));

        Ids(german).Should().Equal(["de1"], "German stems 'Häuser' and 'Haus' alike");
        Ids(english).Should().Equal(["en1"], "English stems 'houses' and 'house' alike");
        Ids(needle).Should().Equal("long");
        present.Should().Equal(["long"], "a text longer than its exact copy is still there");
        (await index.GetAsync(scope, "long", FieldSelection.Default, Cancellation))!.Fields[IndexFields.Text].Should().Be(longText);
    }

    [Theory]
    [InlineData(VectorMetric.Euclidean)]
    [InlineData(VectorMetric.DotProduct)]
    public async Task Another_metric__ranks_and_scores_as_the_port_defines_it(VectorMetric metric)
    {
        var name = Collection();
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Keyword(IndexFields.Kind), FieldSpec.DenseVector(IndexFields.Vector, 2, metric)]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        await index.UpsertAsync(
            [
                new IndexRecord { Id = "near", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Vector = new float[] { 3, 4 } },
                new IndexRecord { Id = "far", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Vector = new float[] { -3, -4 } },
            ],
            Cancellation);

        var hits = (await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 3, 4 }, K: 2) }, Cancellation)).Hits;

        hits.Select(hit => hit.Record.Id).Should().Equal("near", "far");
        if (metric == VectorMetric.Euclidean)
        {
            hits[0].Score.Should().BeApproximately(0, 1e-3, "the similarity is the negated distance");
            hits[1].Score.Should().BeApproximately(-10, 1e-3);
        }
        else
        {
            hits[0].Score.Should().BeApproximately(25, 1e-3, "the similarity is the dot product");
            hits[1].Score.Should().BeApproximately(-25, 1e-3);
        }

        await _store.DropCollectionAsync(name, Cancellation);
    }

    [Fact]
    public async Task A_collection__is_extended_counted_and_dropped__and_what_is_wrong_is_refused()
    {
        var (index, scope) = await SeedAsync();
        var name = Seeded;
        await _store.EnsureCollectionAsync(new CollectionSpec(name, [FieldSpec.Keyword("added_later"), FieldSpec.DenseVector(IndexFields.Vector, 3)]), Cancellation);
        await index.UpsertAsync([Record(scope, "r9", [1, 0, 0], "added", 9) with { Fields = new Dictionary<string, object?> { ["added_later"] = "yes", [IndexFields.Kind] = "chunk" } }], Cancellation);
        var cached = _store.GetIndex(name);

        (await IdsAsync(cached.ScanAsync(new ScanRequest(scope) { Filter = PortFilter.Eq("added_later", "yes") }, Cancellation))).Should().Equal("r9");
        (await _store.GetStatsAsync(name, Cancellation)).RecordCount.Should().Be(6);
        (await index.FacetAsync(new FacetRequest(scope, IndexFields.Ordinal) { MaximumBuckets = 2 }, Cancellation)).Should().HaveCount(2);
        (await index.FacetAsync(new FacetRequest(scope, IndexFields.UpdatedAt) { MaximumBuckets = 1 }, Cancellation)).Single().Value.Kind.Should().Be(FilterValueKind.DateTime);
        (await index.FacetAsync(new FacetRequest(scope, IndexFields.Kind) { MaximumBuckets = 0 }, Cancellation)).Should().BeEmpty();
        (await IdsAsync(index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.UpdatedAt, Descending: true)], Limit = 2 }, Cancellation))).Should().Equal("r9", "r4");
        await FluentActions.Awaiting(() => index.UpsertAsync([Record(scope, "bad", [1, 0], "two dimensions", 1)], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.UpsertAsync([Record(scope, string.Empty, [1, 0, 0], "no id", 1)], Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.FacetAsync(new FacetRequest(scope, IndexFields.Metadata), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => IdsAsync(index.ScanAsync(new ScanRequest(scope) { OrderBy = [new SortField("metadata.author")] }, Cancellation))).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0 }) }, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Regex = new RegexQuery("x") }, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("x")] }, Dense = new DenseQuery(new float[] { 1, 0, 0 }), Fusion = FusionSpec.Custom("mine") }, Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0 }, Field: "other") }, Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();
        await FluentActions.Awaiting(() => index.SearchAsync(new SearchRequest(scope) { Sparse = new SparseQuery(new SparseVector(new[] { 1 }, new[] { 1f })) }, Cancellation))
            .Should().ThrowAsync<CapabilityNotSupportedException>();

        await _store.DropCollectionAsync(name, Cancellation);
        await _store.DropCollectionAsync(name, Cancellation);
        await FluentActions.Awaiting(() => _store.GetStatsAsync(name, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => _store.GetIndex(Collection()).GetAsync(scope, "r0", FieldSelection.Default, Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_search_with_nothing_to_search__finds_nothing()
    {
        var (index, scope) = await SeedAsync();

        var noTextField = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("solar")], Fields = [new FieldBoost(IndexFields.Kind)] } }, Cancellation);
        var phrasesOnly = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Phrases = [new PhraseTerm(["roof", "number"])] }, Limit = 10 }, Cancellation);
        var highlighted = await index.SearchAsync(
            new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new("panels")] }, Dense = new DenseQuery(new float[] { 1, 0, 0 }, K: 2), Highlight = new HighlightSpec(), Limit = 20 }, Cancellation);

        noTextField.Hits.Should().BeEmpty();
        phrasesOnly.Hits.Should().HaveCount(5);
        highlighted.Hits.Where(hit => hit.LexicalScore is not null).Should().OnlyContain(hit => hit.Highlights[IndexFields.Text].Single().Contains("<em>panels</em>", StringComparison.Ordinal));
    }

    private string _seededName = string.Empty;

    private CollectionName Seeded => new(_seededName);

    private static List<string> Ids(SearchResponse response) => [.. response.Hits.Select(hit => hit.Record.Id)];

    private static IndexRecord Record(IndexScope scope, string id, float[] vector, string text, int ordinal, string language = "en") => new()
    {
        Id = id,
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Document = DocumentId.New(),
        Generation = 1,
        Fields = new Dictionary<string, object?>
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Text] = text,
            [IndexFields.Title] = "A title",
            [IndexFields.Language] = language,
            [IndexFields.Ordinal] = ordinal,
            [IndexFields.UpdatedAt] = _day.AddDays(ordinal),
            [IndexFields.SourceUrl] = $"https://example.org/{id}.html",
            [IndexFields.Metadata] = ordinal switch
            {
                0 => new Dictionary<string, object?> { ["author"] = "ada", ["year"] = 2020, ["reviewed"] = true, ["published"] = "2026-03-01T00:00:00Z" },
                1 => new Dictionary<string, object?> { ["author"] = "grace", ["year"] = 2021, ["labels"] = new[] { "red", "blue" }, ["published"] = "2026-03-02T00:00:00Z" },
                2 => JsonSerializer.SerializeToElement(new { author = "ada", year = 2022, published = "2026-03-03T00:00:00Z" }),
                3 => new Dictionary<string, object?> { ["author"] = "grace", ["year"] = 2023.5, ["labels"] = new[] { "blue" }, ["published"] = "2026-03-04T00:00:00Z" },
                _ => new Dictionary<string, object?> { ["author"] = "ada", ["source"] = new Dictionary<string, object?> { ["kind"] = "web" }, ["published"] = "2026-03-05T00:00:00Z" },
            },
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

    private static CollectionName Collection() => new($"st_{IdFactory.System.NewGuid():N}"[..30]);

    // Five records in a collection of their own: "solar roof number n panels", with metadata of every kind.
    private async Task<(ISearchIndex Index, IndexScope Scope)> SeedAsync()
    {
        var name = Collection();
        _seededName = name.Value;
        await _store.EnsureCollectionAsync(new CollectionSpec(name,
        [
            FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Keyword(IndexFields.Language),
            FieldSpec.Integer(IndexFields.Ordinal), FieldSpec.DateTime(IndexFields.UpdatedAt), FieldSpec.Keyword(IndexFields.SourceUrl), FieldSpec.Json(IndexFields.Metadata),
            FieldSpec.DenseVector(IndexFields.Vector, 3),
        ]), Cancellation);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var index = _store.GetIndex(name);
        await index.UpsertAsync([.. Enumerable.Range(0, 5).Select(number => Record(scope, $"r{number}", [1, number / 10f, 0], $"solar roof number {number} panels", number))], Cancellation);
        return (index, scope);
    }
}
