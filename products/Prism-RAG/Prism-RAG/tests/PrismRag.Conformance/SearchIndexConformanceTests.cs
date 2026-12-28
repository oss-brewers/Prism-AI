using System.Collections;
using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-SEARCH</c>: what every search store must do. Derive one class per store and supply a fixture. The
/// cases that only read share one corpus (see <see cref="SearchKit"/>); the cases that write use a workspace
/// of their own. A case whose capability the store does not declare is skipped, or, where the platform has a
/// fallback, run through the reference computation of the kit.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the store.</typeparam>
public abstract class SearchIndexConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : SearchIndexFixture
{
    private static readonly LexicalQuery _solar = new() { Terms = [new WeightedTerm("solar")] };

    private ISearchIndexProvider Provider => Fixture.Provider;

    private ISearchIndex Index => Provider.GetIndex(SearchKit.Collection);

    // ---- Scope ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Scope__a_record_of_another_workspace__is_never_returned()
    {
        var corpus = await Fixture.CorpusAsync();
        var other = new IndexScope(corpus.OtherWorkspace, corpus.OtherDataset);

        var mine = await Index.SearchAsync(Query(corpus.Everything) with { IncludeUnavailable = true }, Cancellation);
        var theirs = await Index.SearchAsync(Query(other), Cancellation);
        var crossed = await Index.SearchAsync(Query(new IndexScope(corpus.Workspace, corpus.OtherDataset)), Cancellation);

        Ids(mine).Should().NotContain("x1").And.Contain("c1");
        Ids(theirs).Should().Equal("x1");
        crossed.Hits.Should().BeEmpty("a dataset id from another workspace gives no access to it");
        (await Index.GetAsync(corpus.Everything, "x1", FieldSelection.Default, Cancellation)).Should().BeNull();
        (await ScanIdsAsync(new ScanRequest(corpus.Everything) { IncludeUnavailable = true })).Should().NotContain("x1");
    }

    [Fact]
    public async Task Scope__a_record_of_a_dataset_outside_the_scope__is_not_returned()
    {
        var corpus = await Fixture.CorpusAsync();
        var invoice = new LexicalQuery { Terms = [new WeightedTerm("invoice")] };

        if (Provider.Capabilities.HasFlag(SearchCapabilities.Lexical))
        {
            var main = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = invoice }, Cancellation);
            var invoices = await Index.SearchAsync(new SearchRequest(corpus.InvoiceScope) { Lexical = invoice }, Cancellation);

            main.Hits.Should().BeEmpty();
            Ids(invoices).Should().BeEquivalentTo("i1", "i2");
        }
        else
        {
            var main = await Index.SearchAsync(Query(corpus.Scope), Cancellation);
            var invoices = await Index.SearchAsync(Query(corpus.InvoiceScope), Cancellation);

            Ids(main).Should().NotContain(["i1", "i2", "i3"]);
            Ids(invoices).Should().BeEquivalentTo("i1", "i2", "i3");
        }

        (await Index.GetAsync(corpus.Scope, "i1", FieldSelection.Default, Cancellation)).Should().BeNull();
        (await Index.GetAsync(corpus.InvoiceScope, "i1", FieldSelection.Default, Cancellation)).Should().NotBeNull();
    }

    [Fact]
    public async Task Scope__the_same_id_in_two_workspaces__is_two_records()
    {
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var first = Own();
        var second = Own();
        await Index.UpsertAsync([Record(first, "shared", "the first workspace"), Record(second, "shared", "the second workspace")], Cancellation);

        var deleted = await Index.DeleteAsync(first, Filter.Eq(IndexFields.Id, "shared"), Cancellation);

        deleted.Should().Be(1);
        (await Index.GetAsync(first, "shared", FieldSelection.Default, Cancellation)).Should().BeNull();
        (await Index.GetAsync(second, "shared", FieldSelection.Default, Cancellation))!.Fields[IndexFields.Text].Should().Be("the second workspace");
    }

    [Fact]
    public async Task Scope__tenants_whose_identifiers_differ_only_by_a_suffix_or_by_case__are_kept_apart()
    {
        // C6.1: the tenant is an opaque string compared ordinally, which every store keeps as a keyword and gives back as written.
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var stem = TenantId.New().Value;
        var dataset = DatasetId.New();
        IndexScope[] scopes =
        [
            new(new TenantId(stem), dataset),
            new(new TenantId($"{stem}.eu_1"), dataset),
            new(new TenantId(stem.ToUpperInvariant()), dataset),
        ];
        await Index.UpsertAsync([.. scopes.Select((scope, at) => Record(scope, "shared", $"tenant {at}"))], Cancellation);

        var deleted = await Index.DeleteAsync(scopes[0], Filter.Eq(IndexFields.Id, "shared"), Cancellation);

        deleted.Should().Be(1);
        (await Index.GetAsync(scopes[0], "shared", FieldSelection.Default, Cancellation)).Should().BeNull();
        for (var at = 1; at < scopes.Length; at++)
        {
            var record = await Index.GetAsync(scopes[at], "shared", FieldSelection.Default, Cancellation);
            record!.Workspace.Should().Be(scopes[at].Workspace, "the tenant is given back as it was written");
            record.Fields[IndexFields.Text].Should().Be($"tenant {at}");
            (await ScanIdsAsync(new ScanRequest(scopes[at]))).Should().Equal("shared");
        }
    }

    [Fact]
    public async Task Collection__never_ensured__is_refused_with_collection_not_found()
    {
        // A dimension no record of the kit has, so the collection was never ensured: a reader takes it for empty (D-R1-02).
        const int dimensions = SearchKit.Dimensions + 7;
        var index = Provider.GetIndex(CollectionName.Chunks(dimensions));
        var request = new SearchRequest(new IndexScope(TenantId.New(), DatasetId.New())) { Limit = 5 };
        request = Provider.Capabilities.HasFlag(SearchCapabilities.Dense)
            ? request with { Dense = new DenseQuery(new float[dimensions], 5) }
            : request with { Lexical = _solar };

        var search = () => index.SearchAsync(request, Cancellation);

        await search.Should().ThrowAsync<CollectionNotFoundException>();
    }

    // ---- Writing -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Upsert__the_same_records_twice__changes_nothing_and_a_new_version_replaces_the_old()
    {
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Own();
        IndexRecord[] records = [Record(scope, "a", "first text"), Record(scope, "b", "second text")];

        await Index.UpsertAsync(records, Cancellation);
        await Index.UpsertAsync(records, Cancellation);
        await Index.UpsertAsync([Record(scope, "a", "first text, revised")], Cancellation);

        (await ScanIdsAsync(new ScanRequest(scope))).Should().BeEquivalentTo("a", "b");
        (await Index.GetAsync(scope, "a", FieldSelection.Default, Cancellation))!.Fields[IndexFields.Text].Should().Be("first text, revised");
    }

    [Fact]
    public async Task Get__by_id__returns_the_record_with_the_fields_that_were_asked_for()
    {
        var corpus = await Fixture.CorpusAsync();

        var plain = await Index.GetAsync(corpus.Scope, "c1", FieldSelection.Default, Cancellation);
        var withVector = await Index.GetAsync(corpus.Scope, "c1", FieldSelection.All, Cancellation);
        var narrow = await Index.GetAsync(corpus.Scope, "c1", FieldSelection.Only(IndexFields.Title), Cancellation);

        plain.Should().NotBeNull();
        plain!.Id.Should().Be("c1");
        plain.Workspace.Should().Be(corpus.Workspace);
        plain.Dataset.Should().Be(corpus.Main);
        plain.Document.Should().Be(corpus.Document);
        plain.Fields[IndexFields.Text].Should().Be("solar power solar panels solar energy");
        plain.Vector.IsEmpty.Should().BeTrue("vectors are returned only when asked for");
        withVector!.Vector.ToArray().Should().Equal(1f, 0f, 0f, 0f);
        narrow!.Fields.Should().ContainKey(IndexFields.Title).And.NotContainKey(IndexFields.Text);
        (await Index.GetAsync(corpus.Scope, "missing", FieldSelection.Default, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task Delete__by_filter__removes_only_what_the_filter_selects_in_the_scope()
    {
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Own();
        var elsewhere = Own();
        await Index.UpsertAsync(
            [
                Record(scope, "a", "one", kind: "chunk"),
                Record(scope, "b", "two", kind: "table"),
                Record(scope, "c", "three", kind: "table"),
                Record(elsewhere, "d", "four", kind: "table"),
            ],
            Cancellation);

        var deleted = await Index.DeleteAsync(scope, Filter.Eq(IndexFields.Kind, "table"), Cancellation);
        var again = await Index.DeleteAsync(scope, Filter.Eq(IndexFields.Kind, "table"), Cancellation);

        deleted.Should().Be(2);
        again.Should().Be(0);
        (await ScanIdsAsync(new ScanRequest(scope))).Should().Equal("a");
        (await ScanIdsAsync(new ScanRequest(elsewhere))).Should().Equal("d");
    }

    [Fact]
    public async Task Filter__on_the_document_id_written_as_the_platform_writes_it__selects_the_documents_records()
    {
        // Found by the chaos suite of WP-9.9: retrieval restricted to documents found nothing on one store, which compared
        // the id given (doc_ and 32 hexadecimal digits, as DocumentId writes it) with the spelling it stored.
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Own();
        var first = DocumentId.New();
        var second = DocumentId.New();
        await Index.UpsertAsync(
            [
                Record(scope, "a", "solar one", vector: [1, 0, 0, 0], document: first),
                Record(scope, "b", "solar two", vector: [0, 1, 0, 0], document: first),
                Record(scope, "c", "solar three", vector: [0, 0, 1, 0], document: second),
            ],
            Cancellation);

        var equal = await ScanIdsAsync(new ScanRequest(scope) { Filter = Filter.Eq(IndexFields.DocumentId, first.ToString()) });
        var member = await ScanIdsAsync(new ScanRequest(scope) { Filter = Filter.In(IndexFields.DocumentId, second.ToString(), DocumentId.New().ToString()) });
        var prefixed = await ScanIdsAsync(new ScanRequest(scope) { Filter = Filter.StartsWith(IndexFields.DocumentId, $"{DocumentId.Prefix}_") });
        var none = await ScanIdsAsync(new ScanRequest(scope) { Filter = Filter.Eq(IndexFields.DocumentId, DocumentId.New().ToString()) });

        equal.Should().BeEquivalentTo(["a", "b"]);
        member.Should().Equal("c");
        prefixed.Should().BeEquivalentTo(["a", "b", "c"], "a text test reads the id as the platform writes it");
        none.Should().BeEmpty();
        if (Provider.Capabilities.HasFlag(SearchCapabilities.Dense))
        {
            var searched = await Index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 1, 0, 0, 0 }, K: 10), Filter = Filter.In(IndexFields.DocumentId, first.ToString()) }, Cancellation);
            Ids(searched).Should().BeEquivalentTo(["a", "b"], "a search restricted to a document finds its records");
        }

        if (Provider.Capabilities.HasFlag(SearchCapabilities.Facets))
        {
            var buckets = await Index.FacetAsync(new FacetRequest(scope, IndexFields.DocumentId), Cancellation);
            buckets.Should().Equal(new FacetBucket(first.ToString(), 2), new FacetBucket(second.ToString(), 1));
        }

        (await Index.DeleteAsync(scope, Filter.Eq(IndexFields.DocumentId, first.ToString()), Cancellation)).Should().Be(2);
        (await ScanIdsAsync(new ScanRequest(scope))).Should().Equal("c");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.PartialUpdate)]
    public async Task Patch__sets_and_removes_fields_of_the_records_the_filter_selects()
    {
        Requires(Provider.Capabilities, SearchCapabilities.PartialUpdate);
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Own();
        await Index.UpsertAsync([Record(scope, "a", "solar one", kind: "chunk"), Record(scope, "b", "solar two", kind: "table")], Cancellation);

        var patched = await Index.PatchAsync(
            scope,
            Filter.Eq(IndexFields.Kind, "table"),
            new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = false, [IndexFields.Language] = "de" }, [IndexFields.Title]),
            Cancellation);

        patched.Should().Be(1);
        var changed = await Index.GetAsync(scope, "b", FieldSelection.Default, Cancellation);
        changed!.Fields[IndexFields.Language].Should().Be("de");
        changed.Fields.Should().NotContainKey(IndexFields.Title);
        changed.Fields[IndexFields.Text].Should().Be("solar two", "a patch leaves the other fields alone");
        Ids(await Index.SearchAsync(Query(scope), Cancellation)).Should().Equal(["a"], "the patched record was switched off");
        (await Index.GetAsync(scope, "a", FieldSelection.Default, Cancellation))!.Fields.Should().ContainKey(IndexFields.Title);
    }

    [Fact]
    public async Task EnsureCollection__is_idempotent_and_may_add_a_field()
    {
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var added = new CollectionSpec(SearchKit.Collection, [.. SearchKit.Spec.Fields, FieldSpec.Keyword("tck_added")]);
        if (Provider.Capabilities.HasFlag(SearchCapabilities.AddFields))
        {
            await Provider.EnsureCollectionAsync(added, Cancellation);
        }
        else
        {
            // C7.2: a store that cannot add a field in place says so, and the schema migration rebuilds the collection instead.
            await FluentActions.Awaiting(() => Provider.EnsureCollectionAsync(added, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
        }

        var scope = Own();

        await Index.UpsertAsync([Record(scope, "a", "one")], Cancellation);

        (await Provider.GetStatsAsync(SearchKit.Collection, Cancellation)).RecordCount.Should().BePositive();
        (await Index.GetAsync(scope, "a", FieldSelection.Default, Cancellation)).Should().NotBeNull();
    }

    // ---- The chunk schema (L03, section 2.1; C7.2) ----------------------------------------------------------

    [Fact]
    public async Task ChunkSchema__an_older_collection__reaches_every_field_of_L03_in_place__keeping_its_records()
    {
        // C7.2: a collection made with fewer fields gains those of the chunk schema where the store adds fields in place;
        // a store that cannot refuses, and the schema migration rebuilds the collection from its records instead.
        var name = new CollectionName($"tck_older_{Unique("c").Replace("-", "_", StringComparison.Ordinal)[..20]}_d{SearchKit.Dimensions}");
        await Provider.EnsureCollectionAsync(new CollectionSpec(name, SearchKit.Spec.Fields), Cancellation);
        var index = Provider.GetIndex(name);
        var scope = Own();
        await index.UpsertAsync([Record(scope, "old", "written before the migration")], Cancellation);
        var current = new CollectionSpec(name, SearchKit.ChunkSpec.Fields);

        if (!Provider.Capabilities.HasFlag(SearchCapabilities.AddFields))
        {
            await FluentActions.Awaiting(() => Provider.EnsureCollectionAsync(current, Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>();
            await Provider.DropCollectionAsync(name, Cancellation);
            return;
        }

        await Provider.EnsureCollectionAsync(current, Cancellation);
        await index.UpsertAsync([Compiled(scope, "entity", "entity", fields => fields[IndexFields.EntityType] = "person")], Cancellation);

        (await index.GetAsync(scope, "old", FieldSelection.Default, Cancellation)).Should().NotBeNull("a record keeps its identifier when fields are added");
        Texts((await index.GetAsync(scope, "entity", FieldSelection.Default, Cancellation))!.Fields[IndexFields.EntityType]).Should().Equal("person");
        if (Provider.Capabilities.HasFlag(SearchCapabilities.FilterPushdown))
        {
            (await ScanIdsAsync(index, new ScanRequest(scope) { Filter = Filter.Eq(IndexFields.EntityType, "person") })).Should().Equal("entity");
        }

        await Provider.DropCollectionAsync(name, Cancellation);
    }

    [Fact]
    public async Task ChunkSchema__the_fields_of_L03_and_the_kinds_entity_community_and_wiki__are_written_and_read_back()
    {
        await Provider.EnsureCollectionAsync(SearchKit.ChunkSpec, Cancellation);
        var index = Provider.GetIndex(SearchKit.ChunkSpec.Name);
        var scope = Own();
        var (first, second, third) = (DocumentId.New().ToString(), DocumentId.New().ToString(), DocumentId.New().ToString());
        await index.UpsertAsync(SchemaRecords(scope, first, second, third), Cancellation);

        var entity = (await index.GetAsync(scope, "entity", FieldSelection.Default, Cancellation))!;
        var community = (await index.GetAsync(scope, "community", FieldSelection.Default, Cancellation))!;
        var wiki = (await index.GetAsync(scope, "wiki", FieldSelection.Default, Cancellation))!;
        var chunk = (await index.GetAsync(scope, "chunk", FieldSelection.Default, Cancellation))!;

        entity.Document.Should().BeNull("a compiled record of dataset scope has no document");
        Texts(entity.Fields[IndexFields.Kind]).Should().Equal("entity");
        Texts(entity.Fields[IndexFields.EntityType]).Should().Equal("person");
        Texts(entity.Fields[IndexFields.SourceDocuments]).Should().BeEquivalentTo([first, second]);
        Texts(entity.Fields[IndexFields.AclDocuments]).Should().Equal(first);
        Texts(community.Fields[IndexFields.Kind]).Should().Equal("community");
        Number(community.Fields[IndexFields.Level]).Should().Be(1);
        Texts(community.Fields[IndexFields.SourceDocuments]).Should().Equal(second);
        Texts(wiki.Fields[IndexFields.Kind]).Should().Equal("wiki");
        Texts(wiki.Fields[IndexFields.SourceDocuments]).Should().BeEquivalentTo([first, third]);
        Texts(wiki.Fields[IndexFields.AclDocuments]).Should().BeEquivalentTo([first, third]);
        Texts(chunk.Fields[IndexFields.ChunkId]).Should().Equal("chunk-1");
        Texts(chunk.Fields[IndexFields.ParentId]).Should().Equal("parent-1");
        Texts(chunk.Fields[IndexFields.HeadingPath]).Should().Equal("Leave", "Annual leave");
        Texts(chunk.Fields[IndexFields.AclPrincipals]).Should().Equal(DocumentAccess.Restricted, "user:ada@example.org");
        chunk.Fields[IndexFields.IsManual].Should().Be(true);
        (await ScanIdsAsync(index, new ScanRequest(scope) { IncludeUnavailable = true })).Should().BeEquivalentTo(["entity", "community", "wiki", "chunk"]);
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.FilterPushdown)]
    public async Task ChunkSchema__the_new_fields_and_kinds__filter_as_L03_says()
    {
        Requires(Provider.Capabilities, SearchCapabilities.FilterPushdown);
        await Provider.EnsureCollectionAsync(SearchKit.ChunkSpec, Cancellation);
        var index = Provider.GetIndex(SearchKit.ChunkSpec.Name);
        var scope = Own();
        var (first, second, third) = (DocumentId.New().ToString(), DocumentId.New().ToString(), DocumentId.New().ToString());
        await index.UpsertAsync(SchemaRecords(scope, first, second, third), Cancellation);

        async Task<List<string>> Selected(Filter filter) => await ScanIdsAsync(index, new ScanRequest(scope) { Filter = filter, IncludeUnavailable = true });

        (await Selected(Filter.In(IndexFields.Kind, "entity", "community", "wiki"))).Should().BeEquivalentTo(["entity", "community", "wiki"]);
        (await Selected(Filter.Not(Filter.In(IndexFields.Kind, "entity", "community")))).Should().BeEquivalentTo(["wiki", "chunk"], "a default search leaves entities and communities out");
        (await Selected(Filter.Eq(IndexFields.EntityType, "person"))).Should().Equal("entity");
        (await Selected(Filter.Eq(IndexFields.Level, 1))).Should().Equal("community");
        (await Selected(Filter.Range(IndexFields.Level, from: 2))).Should().BeEmpty();
        (await Selected(Filter.Eq(IndexFields.SourceDocuments, first))).Should().BeEquivalentTo(["entity", "wiki"]);
        (await Selected(Filter.In(IndexFields.SourceDocuments, second, third))).Should().BeEquivalentTo(["entity", "community", "wiki"]);
        (await Selected(Filter.Eq(IndexFields.AclDocuments, third))).Should().Equal("wiki");
        (await Selected(Filter.Exists(IndexFields.AclDocuments))).Should().BeEquivalentTo(["entity", "wiki"]);
        (await Selected(Filter.Eq(IndexFields.ChunkId, "chunk-1"))).Should().Equal("chunk");
        (await Selected(Filter.Eq(IndexFields.ParentId, "parent-1"))).Should().Equal("chunk");
        (await Selected(Filter.Eq(IndexFields.HeadingPath, "Annual leave"))).Should().Equal("chunk");
        (await Selected(Filter.Eq(IndexFields.IsManual, true))).Should().Equal("chunk");
        (await Selected(Filter.Eq(IndexFields.Pages, 3))).Should().Equal("chunk");
        if (Provider.Capabilities.HasFlag(SearchCapabilities.Dense))
        {
            var searched = await index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 10), Filter = Filter.Eq(IndexFields.Kind, "community") }, Cancellation);
            Ids(searched).Should().Equal(["community"], "a search that names a kind finds its records");
        }
    }

    // ---- Records by tenant and dataset (L03, section 3; C7.2) ----------------------------------------------

    [Fact]
    public async Task Census__counts_a_tenants_records_by_dataset__whichever_datasets_its_rows_name()
    {
        // The tenant erasure's completeness check and the schema migration read past the platform's rows: a store counts a
        // tenant's records by dataset without being told the datasets, and lists the collections it holds.
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var tenant = TenantId.New();
        var other = TenantId.New();
        var (first, second, theirs) = (DatasetId.New(), DatasetId.New(), DatasetId.New());
        var switchedOff = Record(new IndexScope(tenant, first), "a3", "three");
        ((Dictionary<string, object?>)switchedOff.Fields)[IndexFields.Available] = false;
        await Index.UpsertAsync(
            [
                Record(new IndexScope(tenant, first), "a1", "one"),
                Record(new IndexScope(tenant, first), "a2", "two"),
                switchedOff,
                Record(new IndexScope(tenant, second), "b1", "one"),
                Record(new IndexScope(other, theirs), "a1", "the same id in another tenant"),
                Record(new IndexScope(other, theirs), "c2", "two"),
            ],
            Cancellation);

        var collections = await Provider.ListCollectionsAsync(Cancellation);
        var mine = await Index.CountScopesAsync(tenant, Cancellation);
        var everyone = await Index.CountScopesAsync(null, Cancellation);

        collections.Should().Contain(SearchKit.Collection);
        mine.Should().BeEquivalentTo([new ScopeRecordCount(tenant, first, 3), new ScopeRecordCount(tenant, second, 1)], "a switched-off record is counted too");
        everyone.Should().Contain([new ScopeRecordCount(tenant, first, 3), new ScopeRecordCount(tenant, second, 1), new ScopeRecordCount(other, theirs, 2)]);

        await Index.DeleteAsync(new IndexScope(tenant, first), Filter.Eq(IndexFields.DatasetId, first.ToString()), Cancellation);
        (await Index.CountScopesAsync(tenant, Cancellation)).Should().BeEquivalentTo([new ScopeRecordCount(tenant, second, 1)]);
        await FluentActions.Awaiting(() => Provider.GetIndex(new CollectionName($"tck_never_d{SearchKit.Dimensions}")).CountScopesAsync(tenant, Cancellation))
            .Should().ThrowAsync<CollectionNotFoundException>();
    }

    // ---- Filters -------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(SearchKitCases.Filters), MemberType = typeof(SearchKitCases))]
    [RequiresCapability(SearchCapabilities.FilterPushdown)]
    public async Task Filter__each_operator__selects_exactly_the_expected_records(string name, string[] expected)
    {
        Requires(Provider.Capabilities, SearchCapabilities.FilterPushdown);
        var corpus = await Fixture.CorpusAsync();
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var filter = name switch
        {
            "eq keyword" => Filter.Eq(IndexFields.Kind, "table"),
            "eq boolean" => Filter.Eq(IndexFields.Available, false),
            "eq in array" => Filter.Eq(IndexFields.Tags, "solar"),
            "eq number" => Filter.Eq(IndexFields.Ordinal, 2),
            "eq nested" => Filter.Eq("metadata.author", "ada"),
            "in" => Filter.In(IndexFields.Id, "c1", "c8", "missing"),
            "in nothing" => Filter.In(IndexFields.Kind),
            "range numbers" => Filter.Range(IndexFields.Ordinal, 1, 3),
            "range exclusive" => Filter.Range(IndexFields.Ordinal, 1, 3, includeFrom: false, includeTo: false),
            "range open" => Filter.Range(IndexFields.Ordinal, from: 6),
            "range dates" => Filter.Range(IndexFields.UpdatedAt, to: day.AddDays(1)),
            "contains" => Filter.Contains(IndexFields.SourceUrl, "/energy/"),
            "starts with" => Filter.And(Filter.StartsWith(IndexFields.SourceUrl, "https://example.org/energy/c"), Filter.Range(IndexFields.Ordinal, to: 2)),
            "ends with" => Filter.EndsWith(IndexFields.SourceUrl, "/c4.html"),
            "exists" => Filter.Exists(IndexFields.ImageRef),
            "not" => Filter.Not(Filter.Eq(IndexFields.Kind, "table")),
            "not exists" => Filter.Exists(IndexFields.ImageRef).Negate(),
            "and" => Filter.Eq(IndexFields.Kind, "table").AndAlso(Filter.Eq(IndexFields.Title, "Wind")),
            "or" => Filter.Eq(IndexFields.Kind, "table").OrElse(Filter.Eq(IndexFields.Tags, "solar")),
            "nested" => Filter.Or(
                Filter.And(Filter.Eq(IndexFields.Kind, "chunk"), Filter.Eq("metadata.author", "grace"), Filter.Range(IndexFields.Ordinal, to: 2)),
                Filter.And(Filter.Eq(IndexFields.Kind, "table"), Filter.Not(Filter.Eq(IndexFields.Title, "Wind")))),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "The filter case is not known."),
        };

        var scanned = await ScanIdsAsync(new ScanRequest(corpus.Scope) { Filter = filter, IncludeUnavailable = true });
        var searched = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 20), Filter = filter, IncludeUnavailable = true },
            Cancellation);

        scanned.Should().BeEquivalentTo(expected, $"of the filter '{name}'");
        Ids(searched).Should().BeEquivalentTo(expected, "a search applies the filter the same way a scan does");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.FilterPushdown)]
    public async Task Filter__document_access__keeps_open_records__the_callers__and_those_of_unrestricted_datasets()
    {
        // FR-CON-011 (WP-10.2): the access filter of document access lists, as retrieval asks every store to apply it.
        Requires(Provider.Capabilities, SearchCapabilities.FilterPushdown);
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var workspace = TenantId.New();
        var restricted = DatasetId.New();
        var unrestricted = DatasetId.New();
        var scope = new IndexScope(workspace, [restricted, unrestricted]);
        var only = new IndexScope(workspace, [restricted]);

        IndexRecord WithAccess(string id, DatasetId dataset, string[]? principals, float[] vector)
        {
            var record = Record(new IndexScope(workspace, [dataset]), id, $"access {id}", vector: vector);
            if (principals is not null)
            {
                ((Dictionary<string, object?>)record.Fields)[IndexFields.AclPrincipals] = principals;
            }

            return record;
        }

        await Index.UpsertAsync(
            [
                WithAccess("open", restricted, null, [1, 0, 0, 0]),
                WithAccess("empty", restricted, [], [1, 0, 0, 0]),
                WithAccess("mine", restricted, [DocumentAccess.Restricted, "user:a"], [0, 1, 0, 0]),
                WithAccess("group", restricted, [DocumentAccess.Restricted, "group:g", "user:c"], [0, 1, 0, 0]),
                WithAccess("theirs", restricted, [DocumentAccess.Restricted, "user:b"], [0, 0, 1, 0]),
                WithAccess("nobody", restricted, [DocumentAccess.Restricted], [0, 0, 1, 0]),
                WithAccess("owned", unrestricted, [DocumentAccess.Restricted, "user:b"], [0, 0, 0, 1]),
            ],
            Cancellation);

        var filter = DocumentAccess.Filter(["user:a", "group:g"], [unrestricted]);
        var scanned = await ScanIdsAsync(new ScanRequest(scope) { Filter = filter });
        var searched = await Index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 20), Filter = filter }, Cancellation);
        var stranger = await ScanIdsAsync(new ScanRequest(only) { Filter = DocumentAccess.Filter([], []) });

        scanned.Should().BeEquivalentTo(["open", "empty", "mine", "group", "owned"]);
        Ids(searched).Should().BeEquivalentTo(["open", "empty", "mine", "group", "owned"], "a search applies the access filter the same way a scan does");
        stranger.Should().BeEquivalentTo(["open", "empty"], "a caller with no principal reads open records only");

        // A permission sync changes the principals in place (PartialUpdate), without writing the records again.
        if (Provider.Capabilities.HasFlag(SearchCapabilities.PartialUpdate))
        {
            await Index.PatchAsync(only, Filter.Eq(IndexFields.Id, "theirs"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.AclPrincipals] = new[] { DocumentAccess.Restricted, "user:a" } }), Cancellation);
            await Index.PatchAsync(only, Filter.Eq(IndexFields.Id, "mine"), new RecordPatch(remove: [IndexFields.AclPrincipals]), Cancellation);
            await Index.PatchAsync(only, Filter.Eq(IndexFields.Id, "group"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.AclPrincipals] = new[] { DocumentAccess.Restricted, "user:c" } }), Cancellation);

            (await ScanIdsAsync(new ScanRequest(scope) { Filter = filter })).Should().BeEquivalentTo(["open", "empty", "mine", "theirs", "owned"]);
        }
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.FilterPushdown)]
    public async Task Filter__document_access__matches_string_principals_exactly__as_the_identity_provider_names_them()
    {
        // C6.3: access principals are user:<subject> and group:<group> as a token names them, so a store matches the whole
        // string, with its case, its spaces and its punctuation, and never a part of it.
        Requires(Provider.Capabilities, SearchCapabilities.FilterPushdown);
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = new IndexScope(TenantId.New(), [DatasetId.New()]);

        IndexRecord WithAccess(string id, params string[] principals)
        {
            var record = Record(scope, id, $"access {id}");
            ((Dictionary<string, object?>)record.Fields)[IndexFields.AclPrincipals] = new[] { DocumentAccess.Restricted }.Concat(principals).ToArray();
            return record;
        }

        await Index.UpsertAsync(
            [
                WithAccess("address", "user:ada.lovelace+docs@example.org"),
                WithAccess("other-case", "user:Ada.Lovelace+docs@example.org"),
                WithAccess("spaced-group", "group:Engineering Team"),
                WithAccess("provider-group", "group:00uabc123/sales:emea"),
                WithAccess("prefix", "user:ada"),
                WithAccess("accented", "group:Équipe données"),
            ],
            Cancellation);

        var caller = DocumentAccess.Filter(["user:ada.lovelace+docs@example.org", "group:Engineering Team", "group:00uabc123/sales:emea", "group:Équipe données"], []);
        var partial = DocumentAccess.Filter(["user:ada.lovelace", "group:Engineering"], []);

        (await ScanIdsAsync(new ScanRequest(scope) { Filter = caller })).Should().BeEquivalentTo(["address", "spaced-group", "provider-group", "accented"]);
        (await ScanIdsAsync(new ScanRequest(scope) { Filter = partial })).Should().BeEmpty("a principal matches whole, never a part of another");
    }

    // ---- Lexical -------------------------------------------------------------------------------------------

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Lexical__more_occurrences_in_a_shorter_text__rank_higher()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();

        var response = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = _solar }, Cancellation);

        Ids(response).Should().BeEquivalentTo("c1", "c2", "c3", "c6");
        Ids(response)[0].Should().Be("c1", "it says 'solar' three times in a short text");
        Ids(response)[^1].Should().Be("c3", "it says 'solar' once in a long text");
        response.Hits.Select(hit => hit.Score).Should().BeInDescendingOrder();
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Lexical__term_weights__decide_which_term_counts()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();

        var windFirst = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("wind", 5), new WeightedTerm("solar", 1)] } }, Cancellation);
        var solarFirst = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("wind", 1), new WeightedTerm("solar", 5)] } }, Cancellation);

        Ids(windFirst)[0].Should().Be("c4");
        Ids(solarFirst)[0].Should().Be("c1");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Lexical__field_boosts__decide_which_field_counts()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();

        var titleBoosted = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = _solar with { Fields = [new FieldBoost(IndexFields.Title, 10), new FieldBoost(IndexFields.Text, 1)] } }, Cancellation);
        var textOnly = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = _solar with { Fields = [new FieldBoost(IndexFields.Text, 1)] } }, Cancellation);

        Ids(titleBoosted)[0].Should().Be("c5", "it has 'solar' in its title only, and the title counts ten times");
        Ids(textOnly).Should().NotContain("c5");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Lexical__a_phrase__matches_within_its_slop_only()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();

        var exact = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { Phrases = [new PhraseTerm(["solar", "panels"])] } }, Cancellation);
        var loose = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { Phrases = [new PhraseTerm(["solar", "panels"], Slop: 1)] } }, Cancellation);

        Ids(exact).Should().Equal("c1");
        Ids(loose).Should().BeEquivalentTo("c1", "c6");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Lexical__minimum_should_match__sets_how_many_terms_a_record_needs()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();
        var query = new LexicalQuery { Terms = [new WeightedTerm("solar"), new WeightedTerm("power"), new WeightedTerm("homes")] };

        var all = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = query with { MinimumShouldMatch = 1.0 } }, Cancellation);
        var half = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = query with { MinimumShouldMatch = 0.5 } }, Cancellation);
        var any = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = query }, Cancellation);

        Ids(all).Should().BeEquivalentTo("c2", "c3");
        Ids(half).Should().BeEquivalentTo("c1", "c2", "c3");
        Ids(any).Should().BeEquivalentTo("c1", "c2", "c3", "c6");
    }

    // ---- Dense ---------------------------------------------------------------------------------------------

    [Fact]
    [RequiresCapability(SearchCapabilities.Dense)]
    public async Task Dense__returns_the_nearest_neighbours_nearest_first()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Dense);
        var corpus = await Fixture.CorpusAsync();

        var response = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 3) }, Cancellation);

        Ids(response).Should().Equal("c1", "c2", "c3");
        response.Hits.Select(hit => hit.Score).Should().BeInDescendingOrder();
        response.Hits[0].Score.Should().BeApproximately(1.0, 1e-4);
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Dense)]
    public async Task Dense__a_minimum_similarity__drops_what_is_further_away()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Dense);
        var corpus = await Fixture.CorpusAsync();

        var response = await Index.SearchAsync(
            new SearchRequest(corpus.Scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 10, MinimumSimilarity: 0.9) }, Cancellation);

        Ids(response).Should().Equal("c1", "c2");
    }

    // ---- Fusion and rank features ---------------------------------------------------------------------------

    [Theory]
    [InlineData(0.7, 0.3)]
    [InlineData(0.2, 0.8)]
    [InlineData(1.0, 0.0)]
    [RequiresCapability(SearchCapabilities.ServerSideFusion)]
    public async Task Fusion__a_weighted_sum_by_the_store__equals_the_reference_computation(double lexicalWeight, double denseWeight)
    {
        Requires(Provider.Capabilities, SearchCapabilities.ServerSideFusion);
        await FusionEqualsReferenceAsync(FusionSpec.WeightedSum(lexicalWeight, denseWeight));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(1)]
    [RequiresCapability(SearchCapabilities.ServerSideFusion)]
    public async Task Fusion__reciprocal_rank_by_the_store__equals_the_reference_computation(int rankConstant)
    {
        Requires(Provider.Capabilities, SearchCapabilities.ServerSideFusion);
        await FusionEqualsReferenceAsync(FusionSpec.ReciprocalRank(rankConstant));
    }

    [Fact]
    public async Task RankFeatures__add_to_the_score_and_change_the_order()
    {
        var corpus = await Fixture.CorpusAsync();

        var plain = await SearchKit.SearchAsync(Provider, Query(corpus.Scope), Cancellation);
        var byPriority = await SearchKit.SearchAsync(
            Provider, Query(corpus.Scope) with { RankFeatures = new RankFeatures { PriorityWeight = 100 } }, Cancellation);
        var byTag = await SearchKit.SearchAsync(
            Provider,
            Query(corpus.Scope) with { RankFeatures = new RankFeatures { TagWeights = new Dictionary<string, double> { ["featured"] = 100 } } },
            Cancellation);

        Ids(plain)[0].Should().Be("c1");
        Ids(byPriority)[0].Should().Be("c3", "its priority of 1 is worth 100");
        Ids(byTag)[0].Should().Be("c2", "it carries the tag feature that is worth 100");
        byPriority.Hits[0].Score.Should().BeApproximately(plain.Hits.Single(hit => hit.Record.Id == "c3").Score + 100, 1e-6);
        Ids(byPriority).Should().BeEquivalentTo(Ids(plain), "a boost reorders the candidates and adds none");
    }

    // ---- Availability, paging, regular expressions, scans, highlights, facets -----------------------------------

    [Fact]
    public async Task IncludeUnavailable__decides_whether_a_switched_off_record_is_returned()
    {
        var corpus = await Fixture.CorpusAsync();

        var byDefault = await Index.SearchAsync(Query(corpus.Scope), Cancellation);
        var included = await Index.SearchAsync(Query(corpus.Scope) with { IncludeUnavailable = true }, Cancellation);

        Ids(byDefault).Should().NotContain("c7");
        Ids(included).Should().Contain("c7");
        (await ScanIdsAsync(new ScanRequest(corpus.Scope))).Should().NotContain("c7");
        (await ScanIdsAsync(new ScanRequest(corpus.Scope) { IncludeUnavailable = true })).Should().Contain("c7");
    }

    [Fact]
    public async Task Paging__pages_join_up_to_the_unpaged_result()
    {
        var corpus = await Fixture.CorpusAsync();
        var request = new SearchRequest(corpus.Scope) { Lexical = _solar, Dense = new DenseQuery(SearchKit.QueryVector, K: 8) };

        var whole = await SearchKit.SearchAsync(Provider, request with { Limit = 6 }, Cancellation);
        var first = await SearchKit.SearchAsync(Provider, request with { Limit = 2 }, Cancellation);
        var second = await SearchKit.SearchAsync(Provider, request with { Offset = 2, Limit = 2 }, Cancellation);
        var third = await SearchKit.SearchAsync(Provider, request with { Offset = 4, Limit = 2 }, Cancellation);
        var again = await SearchKit.SearchAsync(Provider, request with { Offset = 2, Limit = 2 }, Cancellation);

        Ids(first).Concat(Ids(second)).Concat(Ids(third)).Should().Equal(Ids(whole));
        Ids(again).Should().Equal(Ids(second), "the same page is the same every time");
        whole.Hits.Should().HaveCountGreaterThan(4);
    }

    [Fact]
    public async Task Regex__returns_the_matches_in_reading_order()
    {
        var corpus = await Fixture.CorpusAsync();

        var response = await SearchKit.SearchAsync(Provider, new SearchRequest(corpus.InvoiceScope) { Regex = new RegexQuery(@"INV-\d+") }, Cancellation);
        var caseSensitive = await SearchKit.SearchAsync(
            Provider, new SearchRequest(corpus.InvoiceScope) { Regex = new RegexQuery(@"inv-\d+", IgnoreCase: false) }, Cancellation);

        Ids(response).Should().Equal(["i1", "i2"], "they were written in the other order, and i3 holds no number");
        caseSensitive.Hits.Should().BeEmpty();
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.OrderedScan)]
    public async Task Scan__in_a_given_order__is_stable_and_complete()
    {
        Requires(Provider.Capabilities, SearchCapabilities.OrderedScan);
        var corpus = await Fixture.CorpusAsync();

        var ascending = await ScanIdsAsync(new ScanRequest(corpus.InvoiceScope) { OrderBy = [new SortField(IndexFields.Ordinal)] });
        var descending = await ScanIdsAsync(new ScanRequest(corpus.InvoiceScope) { OrderBy = [new SortField(IndexFields.Ordinal, Descending: true)] });
        var limited = await ScanIdsAsync(new ScanRequest(corpus.InvoiceScope) { OrderBy = [new SortField(IndexFields.Ordinal)], Limit = 2 });
        var byKindThenOrdinal = await ScanIdsAsync(new ScanRequest(corpus.Scope)
        {
            OrderBy = [new SortField(IndexFields.Kind, Descending: true), new SortField(IndexFields.Ordinal)],
            IncludeUnavailable = true,
        });

        ascending.Should().Equal("i1", "i2", "i3");
        descending.Should().Equal("i3", "i2", "i1");
        limited.Should().Equal("i1", "i2");
        byKindThenOrdinal.Should().Equal("c4", "c5", "c1", "c2", "c3", "c6", "c7", "c8");
    }

    [Fact]
    public async Task Scan__without_an_order__returns_every_record_of_the_scope_once()
    {
        var corpus = await Fixture.CorpusAsync();

        var ids = await ScanIdsAsync(new ScanRequest(corpus.Everything) { IncludeUnavailable = true, BatchSize = 3 });

        ids.Should().BeEquivalentTo("c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "i1", "i2", "i3");
        ids.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Lexical)]
    public async Task Highlight__marks_the_terms_of_the_query()
    {
        // Highlighting marks the terms of a lexical query: a store without the lexical leg has nothing to mark.
        Requires(Provider.Capabilities, SearchCapabilities.Lexical);
        var corpus = await Fixture.CorpusAsync();

        var response = await SearchKit.SearchAsync(
            Provider, new SearchRequest(corpus.Scope) { Lexical = _solar, Highlight = new HighlightSpec { PreTag = "[[", PostTag = "]]" } }, Cancellation);

        var top = response.Hits[0];
        top.Record.Id.Should().Be("c1");
        var fragment = top.Highlights.Should().ContainKey(IndexFields.Text).WhoseValue.Should().NotBeEmpty().And.Subject.First();
        fragment.Should().Contain("[[solar]]").And.Contain("power");
        response.Hits.Should().OnlyContain(hit => hit.Highlights.ContainsKey(IndexFields.Text), "every hit matched in the text");
    }

    [Fact]
    [RequiresCapability(SearchCapabilities.Facets)]
    public async Task Facets__count_the_records_by_value()
    {
        Requires(Provider.Capabilities, SearchCapabilities.Facets);
        var corpus = await Fixture.CorpusAsync();

        var kinds = await Index.FacetAsync(new FacetRequest(corpus.Scope, IndexFields.Kind), Cancellation);
        var withUnavailable = await Index.FacetAsync(new FacetRequest(corpus.Scope, IndexFields.Kind) { IncludeUnavailable = true }, Cancellation);
        var tags = await Index.FacetAsync(new FacetRequest(corpus.Scope, IndexFields.Tags), Cancellation);
        var filtered = await Index.FacetAsync(new FacetRequest(corpus.Scope, IndexFields.Kind) { Filter = Filter.Exists(IndexFields.ImageRef) }, Cancellation);
        var one = await Index.FacetAsync(new FacetRequest(corpus.Scope, IndexFields.Kind) { MaximumBuckets = 1 }, Cancellation);

        kinds.Should().Equal(new FacetBucket("chunk", 5), new FacetBucket("table", 2));
        withUnavailable.Should().Contain(new FacetBucket("chunk", 6));
        tags.Should().Equal(new FacetBucket("energy", 2), new FacetBucket("solar", 1));
        filtered.Should().Equal(new FacetBucket("table", 1));
        one.Should().Equal(new FacetBucket("chunk", 5));
    }

    [Fact]
    public async Task Text__outside_ascii__comes_back_as_it_went_in()
    {
        var corpus = await Fixture.CorpusAsync();

        var record = await Index.GetAsync(corpus.Scope, "c8", FieldSelection.Default, Cancellation);

        record!.Fields[IndexFields.Text].Should().Be("太陽光発電 and café résumé naïve Ünïcödé");
        record.Fields[IndexFields.Title].Should().Be("日本語のタイトル");

        if (Provider.Capabilities.HasFlag(SearchCapabilities.Lexical))
        {
            var accented = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { RawText = "café" } }, Cancellation);
            var ideographs = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { RawText = "太陽光発電" } }, Cancellation);

            Ids(accented).Should().Equal("c8");
            Ids(ideographs).Should().Equal("c8");
        }
    }

    // ---- Bulk ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Bulk__many_records__are_written_found_and_removed()
    {
        await Provider.EnsureCollectionAsync(SearchKit.Spec, Cancellation);
        var scope = Own();
        var count = Fixture.BulkRecords;
        var needles = new HashSet<int> { 17, count / 2, count - 1 };

        foreach (var batch in Enumerable.Range(0, count).Chunk(1_000))
        {
            await Index.UpsertAsync(
                [.. batch.Select(number => Record(
                    scope,
                    $"bulk-{number:D6}",
                    needles.Contains(number) ? $"record {number} holds the needle" : $"record {number} holds hay",
                    // The hay leans towards the needle by different amounts, all short of it: an approximate index walks
                    // its graph towards the query, and finds the needle only when each step can come closer. Hay at
                    // nearly one distance from the query (nearly orthogonal to it) left the walk, and the needle, to chance.
                    vector: number == 17 ? new float[] { 0, 0, 1, 0 } : new float[] { 1, (number % 7) / 10f, ((number % 89) + 1) / 100f, 0 }))],
                Cancellation);
        }

        var scanned = 0;
        await foreach (var _ in Index.ScanAsync(new ScanRequest(scope) { Fields = FieldSelection.Only(IndexFields.Kind) }, Cancellation))
        {
            scanned++;
        }

        scanned.Should().Be(count);

        if (Provider.Capabilities.HasFlag(SearchCapabilities.Lexical))
        {
            var found = await Index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("needle")] } }, Cancellation);
            Ids(found).Should().BeEquivalentTo(needles.Select(number => $"bulk-{number:D6}"));
        }

        if (Provider.Capabilities.HasFlag(SearchCapabilities.Dense))
        {
            var nearest = await Index.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(new float[] { 0, 0, 1, 0 }, K: 1) }, Cancellation);
            Ids(nearest).Should().Equal("bulk-000017");
        }

        (await Index.DeleteAsync(scope, Filter.Exists(IndexFields.Kind), Cancellation)).Should().Be(count);
        (await ScanIdsAsync(new ScanRequest(scope))).Should().BeEmpty();
    }

    private static IndexScope Own() => new(TenantId.New(), DatasetId.New());

    // The search of the cases about scope, availability and rank features: the lexical leg for "solar" where the store has
    // one, and otherwise the dense leg over every record of the scope, which a store without the lexical leg can answer.
    private SearchRequest Query(IndexScope scope) => Provider.Capabilities.HasFlag(SearchCapabilities.Lexical)
        ? new SearchRequest(scope) { Lexical = _solar }
        : new SearchRequest(scope) { Dense = new DenseQuery(SearchKit.QueryVector, K: 20) };

    private static IndexRecord Record(IndexScope scope, string id, string text, string kind = "chunk", float[]? vector = null, DocumentId? document = null) => new()
    {
        Id = id,
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Document = document,
        Generation = 1,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = kind,
            [IndexFields.Text] = text,
            [IndexFields.Title] = "A title",
            [IndexFields.Available] = true,
        },
        Vector = vector ?? [0, 0, 0, 1],
    };

    private static List<string> Ids(SearchResponse response) => [.. response.Hits.Select(hit => hit.Record.Id)];

    private Task<List<string>> ScanIdsAsync(ScanRequest request) => ScanIdsAsync(Index, request);

    private static async Task<List<string>> ScanIdsAsync(ISearchIndex index, ScanRequest request)
    {
        var ids = new List<string>();
        await foreach (var record in index.ScanAsync(request, Cancellation))
        {
            ids.Add(record.Id);
        }

        return ids;
    }

    // A compiled record of dataset scope (L03, section 2.2): no document, generation 0, the artifact's key as its chunk id.
    private static IndexRecord Compiled(IndexScope scope, string id, string kind, Action<Dictionary<string, object?>> more, float[]? vector = null)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = kind,
            [IndexFields.ChunkId] = $"{kind}/{id}",
            [IndexFields.Title] = $"The {kind}",
            [IndexFields.Text] = $"what the {kind} says",
            [IndexFields.Available] = true,
        };
        more(fields);
        return new IndexRecord { Id = id, Workspace = scope.Workspace, Dataset = scope.Datasets[0], Document = null, Generation = 0, Fields = fields, Vector = vector ?? [0, 1, 0, 0] };
    }

    // An entity, a community, a wiki page and a chunk with the fields of L03, section 2.1 that the kit's corpus leaves out.
    private static IReadOnlyList<IndexRecord> SchemaRecords(IndexScope scope, string first, string second, string third)
    {
        var chunk = Record(scope, "chunk", "Annual leave is twenty-five days.", kind: "text", vector: [1, 0, 0, 0], document: DocumentId.Parse(first));
        var fields = (Dictionary<string, object?>)chunk.Fields;
        fields[IndexFields.ChunkId] = "chunk-1";
        fields[IndexFields.ParentId] = "parent-1";
        fields[IndexFields.HeadingPath] = new[] { "Leave", "Annual leave" };
        fields[IndexFields.Pages] = new[] { 3, 4 };
        fields[IndexFields.IsManual] = true;
        fields[IndexFields.AclPrincipals] = new[] { DocumentAccess.Restricted, "user:ada@example.org" };
        return
        [
            Compiled(scope, "entity", "entity", entity =>
            {
                entity[IndexFields.EntityType] = "person";
                entity[IndexFields.SourceDocuments] = new[] { first, second };
                entity[IndexFields.AclDocuments] = new[] { first };
            }, vector: [0, 1, 0, 0]),
            Compiled(scope, "community", "community", community =>
            {
                community[IndexFields.Level] = 1L;
                community[IndexFields.Summary] = "the people of the handbook";
                community[IndexFields.SourceDocuments] = new[] { second };
            }, vector: [0, 0, 1, 0]),
            Compiled(scope, "wiki", "wiki", wiki =>
            {
                wiki[IndexFields.SourceDocuments] = new[] { first, third };
                wiki[IndexFields.AclDocuments] = new[] { first, third };
            }, vector: [0, 0, 0, 1]),
            chunk,
        ];
    }

    // The values of a field as text, whatever the store hands back: one value, a list, or JSON.
    private static List<string> Texts(object? value) => value switch
    {
        null => [],
        string text => [text],
        JsonElement { ValueKind: JsonValueKind.Array } array => [.. array.EnumerateArray().SelectMany(item => Texts(item))],
        JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        JsonElement element => [element.GetRawText()],
        IEnumerable items => [.. items.Cast<object?>().SelectMany(Texts)],
        _ => [Convert.ToString(value, CultureInfo.InvariantCulture)!],
    };

    private static long Number(object? value) => value is JsonElement element ? element.GetInt64() : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private async Task FusionEqualsReferenceAsync(FusionSpec fusion)
    {
        var corpus = await Fixture.CorpusAsync();
        var lexical = _solar with { K = 10 };
        var dense = new DenseQuery(SearchKit.QueryVector, K: 5);

        var byStore = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = lexical, Dense = dense, Fusion = fusion, Limit = 20 }, Cancellation);
        var lexicalOnly = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = lexical, Limit = lexical.K }, Cancellation);
        var denseOnly = await Index.SearchAsync(new SearchRequest(corpus.Scope) { Dense = dense, Limit = dense.K }, Cancellation);
        var reference = SearchKit.Fuse(lexicalOnly.Hits, denseOnly.Hits, fusion);

        Ids(byStore).Should().Equal(reference.Select(hit => hit.Record.Id), "the store fuses the way the reference does");
        byStore.Hits.Select(hit => hit.Score).Should().Equal(reference.Select(hit => hit.Score), (actual, expected) => Math.Abs(actual - expected) < 1e-6);
    }
}

/// <summary>The cases of the search kit that are data. They live outside the generic kit class so that xUnit can find them by type.</summary>
public static class SearchKitCases
{
    /// <summary>Each filter case by name, with the ids of the records of the main dataset it must select.</summary>
    public static TheoryData<string, string[]> Filters => new()
    {
        { "eq keyword", ["c4", "c5"] },
        { "eq boolean", ["c7"] },
        { "eq in array", ["c1"] },
        { "eq number", ["c3"] },
        { "eq nested", ["c1", "c3", "c5", "c7"] },
        { "in", ["c1", "c8"] },
        { "in nothing", [] },
        { "range numbers", ["c2", "c3", "c4"] },
        { "range exclusive", ["c3"] },
        { "range open", ["c7", "c8"] },
        { "range dates", ["c1", "c2"] },
        { "contains", ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8"] },
        { "starts with", ["c1", "c2", "c3"] },
        { "ends with", ["c4"] },
        { "exists", ["c5"] },
        { "not", ["c1", "c2", "c3", "c6", "c7", "c8"] },
        { "not exists", ["c1", "c2", "c3", "c4", "c6", "c7", "c8"] },
        { "and", ["c4"] },
        { "or", ["c1", "c4", "c5"] },
        { "nested", ["c2", "c5"] },
    };
}
