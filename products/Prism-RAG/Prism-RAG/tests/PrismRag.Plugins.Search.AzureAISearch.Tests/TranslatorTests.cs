using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch.Tests;

/// <summary>The portable filter as OData, the lexical leg as the Lucene syntax, and the index definition read back.</summary>
[Trait("Category", "Unit")]
public sealed class AzureTranslatorTests
{
    private static readonly AzureSearchLayout _layout = new(SearchKit.Collection, SearchKit.Spec.Fields);

    /// <summary>Each filter case of the search kit, with the OData filter it is sent as.</summary>
    public static TheoryData<string, string> Filters => new()
    {
        { "eq keyword", "kind eq 'table'" },
        { "eq boolean", "available eq false" },
        { "eq in array", "tags/any(v: v eq 'solar')" },
        { "eq number", "ordinal eq 2" },
        { "eq nested", "metadata__leaves/any(l: l eq 'metadata.author\u001fada')" },
        { "in", "search.in(id, 'c1|c8|missing', '|')" },
        { "in nothing", "false" },
        { "range numbers", "ordinal ge 1 and ordinal le 3" },
        { "range exclusive", "ordinal gt 1 and ordinal lt 3" },
        { "range open", "ordinal ge 6" },
        { "range dates", "updated_at le 2026-01-02T00:00:00.0000000Z" },
        { "contains", "search.ismatch('/.*\\/energy\\/.*/', 'source_url', 'full', 'any')" },
        { "starts with", "(search.ismatch('/https:\\/\\/example\\.org\\/energy\\/c.*/', 'source_url', 'full', 'any')) and (ordinal le 2)" },
        { "ends with", "search.ismatch('/.*\\/c4\\.html/', 'source_url', 'full', 'any')" },
        { "exists", "image_ref ne null" },
        { "not", "not (kind eq 'table')" },
        { "not exists", "not (image_ref ne null)" },
        { "and", "(kind eq 'table') and (title eq 'Wind')" },
        { "or", "(kind eq 'table') or (tags/any(v: v eq 'solar'))" },
        {
            "nested",
            "((kind eq 'chunk') and (metadata__leaves/any(l: l eq 'metadata.author\u001fgrace')) and (ordinal le 2)) or ((kind eq 'table') and (not (title eq 'Wind')))"
        },
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public void Each_filter_case_of_the_kit__is_the_OData_filter_the_service_documents(string name, string expected)
    {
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
            _ => Filter.Or(
                Filter.And(Filter.Eq(IndexFields.Kind, "chunk"), Filter.Eq("metadata.author", "grace"), Filter.Range(IndexFields.Ordinal, to: 2)),
                Filter.And(Filter.Eq(IndexFields.Kind, "table"), Filter.Not(Filter.Eq(IndexFields.Title, "Wind")))),
        };

        AzureFilterTranslator.Translate(filter, _layout).Should().Be(expected, name);
    }

    public static TheoryData<Filter, string> MoreFilters => new()
    {
        { Filter.Eq(IndexFields.Kind, FilterValue.Null), "kind eq null" },
        { Filter.Eq(IndexFields.Tags, FilterValue.Null), "not tags/any()" },
        { Filter.Eq("metadata.author", FilterValue.Null), "not metadata__paths/any(p: p eq 'metadata.author')" },
        { Filter.Eq("missing", "x"), "false" },
        { Filter.Eq("missing", FilterValue.Null), "true" },
        { Filter.Eq(IndexFields.Ordinal, "two"), "false" },
        { Filter.Eq(IndexFields.Ordinal, 2.0), "ordinal eq 2" },
        { Filter.Eq(IndexFields.Ordinal, 2.5), "ordinal eq 2.5" },
        { Filter.Eq(IndexFields.Priority, 1), "priority eq 1" },
        { Filter.Eq(IndexFields.Priority, 0.25), "priority eq 0.25" },
        { Filter.Eq(IndexFields.Available, "yes"), "false" },
        { Filter.Eq(IndexFields.UpdatedAt, "2026-01-01T00:00:00Z"), "updated_at eq 2026-01-01T00:00:00.0000000Z" },
        { Filter.Eq(IndexFields.UpdatedAt, "soon"), "false" },
        { Filter.Eq(IndexFields.Title, "it's"), "title eq 'it''s'" },
        { Filter.Eq(IndexFields.Kind, true), "kind eq 'true'" },
        { Filter.Eq(IndexFields.Vector, "x"), "false" },
        { Filter.Eq(IndexFields.Metadata, "x"), "false" },
        { Filter.Eq(IndexFields.Generation, 3), "generation eq 3" },
        { Filter.Eq(IndexFields.Pages, 4), "pages/any(v: v eq 4)" },
        { Filter.In(IndexFields.Tags, "a", "b"), "tags/any(v: search.in(v, 'a|b', '|'))" },
        { Filter.In(IndexFields.Kind, "a|b", "c"), "search.in(kind, 'a|b,c', ',')" },
        { Filter.In(IndexFields.Kind, "only"), "kind eq 'only'" },
        { Filter.In(IndexFields.Kind, "|,;~^\u001e", "x"), "kind eq '|,;~^\u001e' or kind eq 'x'" },
        { Filter.In(IndexFields.Ordinal, 1, 2), "(ordinal eq 1) or (ordinal eq 2)" },
        { Filter.In(IndexFields.Ordinal, "one"), "false" },
        { Filter.In("missing", "a"), "false" },
        { Filter.In("metadata.author", "ada", "grace"), "(metadata__leaves/any(l: l eq 'metadata.author\u001fada')) or (metadata__leaves/any(l: l eq 'metadata.author\u001fgrace'))" },
        { Filter.Range(IndexFields.Pages, 2, 4), "pages/any(v: v ge 2 and v le 4)" },
        { Filter.Range(IndexFields.Ordinal), "ordinal ne null" },
        { Filter.Range(IndexFields.Ordinal, "a"), "false" },
        { Filter.Range(IndexFields.Ordinal, 1, "b"), "false" },
        { Filter.Range("missing", 1), "false" },
        { Filter.Range(IndexFields.Kind, "a", "m"), "kind ge 'a' and kind le 'm'" },
        { Filter.Range("metadata.year", 1800, 1900), "metadata__typed/any(t: t/p eq 'metadata.year' and t/n ge 1800 and t/n le 1900)" },
        { Filter.Range("metadata.at", from: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), "metadata__typed/any(t: t/p eq 'metadata.at' and t/d ge 2026-01-01T00:00:00.0000000Z)" },
        { Filter.Exists("metadata.author"), "metadata__paths/any(p: p eq 'metadata.author')" },
        { Filter.Exists(IndexFields.Metadata), "metadata__paths/any()" },
        { Filter.Exists(IndexFields.Tags), "tags/any()" },
        { Filter.Exists(IndexFields.Vector), "false" },
        { Filter.Contains("missing", "x"), "false" },
        { Filter.StartsWith(IndexFields.DocumentId, "doc_"), "search.ismatch('/doc_.*/', 'document_id', 'full', 'any')" },
        { Filter.Contains(IndexFields.Kind, "a.b?c+d*e|f{g}h[i]j(k)l\"m\\n#o@p&q<r>s~t"), "search.ismatch('/.*a\\.b\\?c\\+d\\*e\\|f\\{g\\}h\\[i\\]j\\(k\\)l\\\"m\\\\n\\#o\\@p\\&q\\<r\\>s\\~t.*/', 'kind', 'full', 'any')" },
        { Filter.Contains(IndexFields.Kind, "it's"), "search.ismatch('/.*it''s.*/', 'kind', 'full', 'any')" },
        { new AndFilter([]), "true" },
        { new OrFilter([]), "false" },
    };

    [Theory]
    [MemberData(nameof(MoreFilters))]
    public void Every_operator_over_every_kind_of_field__has_its_OData_form(Filter filter, string expected) =>
        AzureFilterTranslator.Translate(filter, _layout).Should().Be(expected);

    [Fact]
    public void A_scope_id_given_as_a_plain_uuid__is_compared_in_the_platform_s_spelling()
    {
        var document = DocumentId.New();
        var workspace = TenantId.New();
        var dataset = DatasetId.New();

        AzureFilterTranslator.Translate(Filter.Eq(IndexFields.DocumentId, document.Value.ToString()), _layout).Should().Be($"document_id eq '{document}'");
        AzureFilterTranslator.Translate(Filter.Eq(IndexFields.TenantId, workspace.Value), _layout).Should().Be($"tenant_id eq '{workspace}'");
        AzureFilterTranslator.Translate(Filter.Eq(IndexFields.TenantId, Guid.Empty.ToString()), _layout).Should().Be($"tenant_id eq '{Guid.Empty}'", "the tenant is an opaque string, kept as written");
        AzureFilterTranslator.Translate(Filter.Eq(IndexFields.DatasetId, dataset.Value.ToString()), _layout).Should().Be($"dataset_id eq '{dataset}'");
        AzureFilterTranslator.Translate(Filter.Eq(IndexFields.Kind, Guid.Empty.ToString()), _layout).Should().Be($"kind eq '{Guid.Empty}'");
    }

    [Fact]
    public void A_text_test_the_service_cannot_run__and_a_range_over_text_inside_JSON__are_refused()
    {
        FluentActions.Invoking(() => AzureFilterTranslator.Translate(Filter.Contains(IndexFields.Text, "solar"), _layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureFilterTranslator.Translate(Filter.StartsWith("metadata.author", "a"), _layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureFilterTranslator.Translate(Filter.Range("metadata.author", "a"), _layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureFilterTranslator.Translate(Filter.Range("metadata.year", 1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), _layout)).Should().Throw<PermanentPortException>();
    }

    [Fact]
    public void The_scope__names_the_workspace_and_its_datasets_and_leaves_out_what_is_switched_off()
    {
        var workspace = TenantId.New();
        var first = DatasetId.New();
        var second = DatasetId.New();
        var datasets = new IndexScope(workspace, first, second).Datasets.Select(dataset => dataset.ToString()).ToArray();
        var withoutAvailability = new AzureSearchLayout(SearchKit.Collection, [FieldSpec.Keyword(IndexFields.Kind)]);

        AzureFilterTranslator.Scope(new IndexScope(workspace, first, second), includeUnavailable: false, Filter.Eq(IndexFields.Kind, "table"), _layout)
            .Should().Be($"tenant_id eq '{workspace}' and search.in(dataset_id, '{datasets[0]}|{datasets[1]}', '|') and available ne false and (kind eq 'table')");
        AzureFilterTranslator.Scope(new IndexScope(workspace, first), includeUnavailable: true, null, _layout)
            .Should().Be($"tenant_id eq '{workspace}' and dataset_id eq '{first}'");
        AzureFilterTranslator.Scope(new IndexScope(workspace, first), includeUnavailable: false, null, withoutAvailability)
            .Should().Be($"tenant_id eq '{workspace}' and dataset_id eq '{first}'");
    }

    [Fact]
    public void A_lexical_query__weights_each_term_in_each_field_and_quotes_each_phrase_with_its_slop()
    {
        var query = new LexicalQuery
        {
            Terms = [new WeightedTerm("solar", 2), new WeightedTerm("c++"), new WeightedTerm(" ", 1), new WeightedTerm("zero", 0)],
            Phrases = [new PhraseTerm(["solar", "panels"], Slop: 1, Weight: 3), new PhraseTerm(["exact", "words"])],
            Fields = [new FieldBoost(IndexFields.Title, 10), new FieldBoost(IndexFields.Text), new FieldBoost(IndexFields.Ordinal)],
        };

        var (search, fields) = AzureLexicalQuery.Build(query, _layout)!.Value;

        search.Should().Be(
            "title:solar^20 text:solar^2 title:c\\+\\+^10 text:c\\+\\+^1 "
            + "title:\"solar panels\"~1^30 text:\"solar panels\"~1^3 title:\"exact words\"^10 text:\"exact words\"^1");
        fields.Should().Equal(IndexFields.Title, IndexFields.Text);
    }

    [Fact]
    public void A_minimum_share_of_terms__is_a_required_clause_of_every_combination_of_that_many_terms()
    {
        var query = new LexicalQuery { Terms = [new WeightedTerm("solar"), new WeightedTerm("power"), new WeightedTerm("homes")], Fields = [new FieldBoost(IndexFields.Text)] };

        AzureLexicalQuery.Build(query with { MinimumShouldMatch = 0.5 }, _layout)!.Value.Search
            .Should().Be("+((text:solar AND text:power) OR (text:solar AND text:homes) OR (text:power AND text:homes)) text:solar^1 text:power^1 text:homes^1");
        AzureLexicalQuery.Build(query with { MinimumShouldMatch = 1.0, Fields = [] }, _layout)!.Value.Search
            .Should().StartWith("+(((text:solar OR title:solar) AND (text:power OR title:power) AND (text:homes OR title:homes))) ");
        AzureLexicalQuery.Build(query with { MinimumShouldMatch = 0.2 }, _layout)!.Value.Search.Should().NotStartWith("+");
    }

    [Fact]
    public void A_minimum_share_of_many_terms__that_needs_too_many_combinations_is_refused()
    {
        var query = new LexicalQuery { Terms = [.. Enumerable.Range(0, 20).Select(number => new WeightedTerm($"t{number}"))], MinimumShouldMatch = 0.5 };

        FluentActions.Invoking(() => AzureLexicalQuery.Build(query, _layout)).Should().Throw<PermanentPortException>();
    }

    [Fact]
    public void Raw_text__is_escaped_and_searched_in_the_text_fields_and_an_empty_query_searches_nothing()
    {
        var raw = AzureLexicalQuery.Build(new LexicalQuery { RawText = "café (a:b) -c" }, _layout)!.Value;
        raw.Search.Should().Be("café \\(a\\:b\\) \\-c");
        raw.Fields.Should().Equal(IndexFields.Text, IndexFields.Title);
        AzureLexicalQuery.Build(new LexicalQuery { RawText = " " }, _layout).Should().BeNull();
        AzureLexicalQuery.Build(new LexicalQuery { Terms = [new WeightedTerm("x")], Fields = [new FieldBoost("missing")] }, _layout).Should().BeNull();
        AzureLexicalQuery.Build(new LexicalQuery { Terms = [new WeightedTerm("x")] }, new AzureSearchLayout(SearchKit.Collection, [FieldSpec.Keyword(IndexFields.Kind)])).Should().BeNull();
    }

    [Fact]
    public void An_index_definition__holds_every_field_as_the_service_documents_it_and_reads_back_as_the_same_fields()
    {
        var spec = new CollectionSpec(SearchKit.Collection,
        [
            .. SearchKit.Spec.Fields,
            FieldSpec.Text("german", language: "de"),
            FieldSpec.Text("notes", isArray: true),
            FieldSpec.Keyword("heading_path", isArray: true),
            FieldSpec.DenseVector("dot", 3, VectorMetric.DotProduct),
            FieldSpec.DenseVector("near", 3, VectorMetric.Euclidean),
        ]);
        var options = new AzureAISearchOptions { HnswM = 8, HnswEfConstruction = 200, HnswEfSearch = 300 };

        var definition = new AzureSearchLayout(spec.Name, spec.Fields).Definition("tck-chunks-d4", options);
        var fields = definition["fields"]!.AsArray().OfType<JsonObject>().ToDictionary(field => field["name"]!.GetValue<string>());

        definition["name"]!.GetValue<string>().Should().Be("tck-chunks-d4");
        fields[AzureSearchLayout.KeyField]["key"]!.GetValue<bool>().Should().BeTrue();
        fields[IndexFields.TenantId]["analyzer"]!.GetValue<string>().Should().Be("keyword");
        fields[IndexFields.TenantId]["filterable"]!.GetValue<bool>().Should().BeTrue();
        fields[IndexFields.Generation]["type"]!.GetValue<string>().Should().Be("Edm.Int64");
        fields[IndexFields.Text]["analyzer"]!.GetValue<string>().Should().Be("standard.lucene");
        fields["german"]["analyzer"]!.GetValue<string>().Should().Be("de.lucene");
        fields[IndexFields.Tags]["type"]!.GetValue<string>().Should().Be("Collection(Edm.String)");
        fields[IndexFields.Tags]["sortable"]!.GetValue<bool>().Should().BeFalse();
        fields[IndexFields.Pages]["type"]!.GetValue<string>().Should().Be("Collection(Edm.Int64)");
        fields[IndexFields.Priority]["type"]!.GetValue<string>().Should().Be("Edm.Double");
        fields[IndexFields.UpdatedAt]["type"]!.GetValue<string>().Should().Be("Edm.DateTimeOffset");
        fields[IndexFields.Metadata]["filterable"]!.GetValue<bool>().Should().BeFalse();
        fields[AzureSearchLayout.Leaves(IndexFields.Metadata)]["type"]!.GetValue<string>().Should().Be("Collection(Edm.String)");
        fields[AzureSearchLayout.Typed(IndexFields.Metadata)]["type"]!.GetValue<string>().Should().Be("Collection(Edm.ComplexType)");
        fields[IndexFields.Vector]["type"]!.GetValue<string>().Should().Be("Collection(Edm.Single)");
        fields[IndexFields.Vector]["dimensions"]!.GetValue<int>().Should().Be(4);
        fields[IndexFields.Vector]["vectorSearchProfile"]!.GetValue<string>().Should().Be("prismrag-cosine");
        fields["dot"]["vectorSearchProfile"]!.GetValue<string>().Should().Be("prismrag-dotProduct");
        definition["vectorSearch"]!["profiles"]!.AsArray().Select(profile => profile!["name"]!.GetValue<string>()).Should().Equal("prismrag-cosine", "prismrag-dotProduct", "prismrag-euclidean");
        var hnsw = definition["vectorSearch"]!["algorithms"]![0]!;
        hnsw["kind"]!.GetValue<string>().Should().Be("hnsw");
        hnsw["hnswParameters"]!["m"]!.GetValue<int>().Should().Be(8);
        hnsw["hnswParameters"]!["efConstruction"]!.GetValue<int>().Should().Be(200);
        hnsw["hnswParameters"]!["efSearch"]!.GetValue<int>().Should().Be(300);
        hnsw["hnswParameters"]!["metric"]!.GetValue<string>().Should().Be("cosine");

        var read = AzureSearchLayout.Read(spec.Name, definition);
        read.Fields.Select(field => (field.Name, field.Type, field.IsArray, field.Dimensions, field.Metric)).Should().BeEquivalentTo(
            spec.Fields.Select(field => (field.Name, field.Type, field.IsArray, field.Dimensions, field.Metric)));
    }

    [Fact]
    public void A_field_the_service_cannot_hold__and_an_index_the_plugin_did_not_make__are_refused()
    {
        var options = new AzureAISearchOptions();

        FluentActions.Invoking(() => AzureSearchLayout.FieldDefinitions(FieldSpec.SparseVector(SparseQuery.DefaultField), options).ToList()).Should().Throw<CapabilityNotSupportedException>();
        FluentActions.Invoking(() => AzureSearchLayout.FieldDefinitions(FieldSpec.Keyword("a__b"), options).ToList()).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchLayout.FieldDefinitions(FieldSpec.Keyword("_a"), options).ToList()).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchLayout.Read(SearchKit.Collection, new JsonObject { ["fields"] = new JsonArray() })).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchLayout.Read(SearchKit.Collection, new JsonObject
        {
            ["fields"] = new JsonArray
            {
                new JsonObject { ["name"] = AzureSearchLayout.KeyField, ["type"] = "Edm.String" },
                new JsonObject { ["name"] = "location", ["type"] = "Edm.GeographyPoint" },
            },
        })).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => new AzureSearchLayout(SearchKit.Collection, SearchKit.Spec.Fields).Extend(new CollectionSpec(SearchKit.Collection, [FieldSpec.Integer(IndexFields.Kind)])))
            .Should().Throw<PermanentPortException>();
    }

    [Fact]
    public void A_record__is_a_document_with_its_key_scope_typed_values_and_JSON_leaves_and_reads_back_as_it_went_in()
    {
        var instant = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1));
        var record = new IndexRecord
        {
            Id = "c/1+x",
            Workspace = TenantId.New(),
            Dataset = DatasetId.New(),
            Document = DocumentId.New(),
            Generation = 2,
            Fields = new Dictionary<string, object?>
            {
                [IndexFields.Kind] = "chunk",
                [IndexFields.Ordinal] = 3,
                [IndexFields.Text] = "太陽光発電 café",
                [IndexFields.Tags] = new[] { "a", "b" },
                [IndexFields.Pages] = new[] { 4, 5 },
                [IndexFields.Priority] = 1,
                [IndexFields.Available] = true,
                [IndexFields.UpdatedAt] = instant,
                [IndexFields.Language] = 7,
                [IndexFields.ImageRef] = null,
                [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = "ada", ["year"] = 1843, ["at"] = "2026-01-01T00:00:00Z", ["flag"] = true, ["list"] = new object[] { 1.5, "x" } },
                [IndexFields.TagFeatures] = new Dictionary<string, object?> { ["featured"] = 1.0 },
                [IndexFields.Id] = "ignored",
            },
            Vector = new float[] { 1, 0, 0, 0 },
        };
        var layout = new AzureSearchLayout(SearchKit.Collection, SearchKit.Spec.Fields);

        var document = AzureSearchCodec.Document(record, layout);
        var back = AzureSearchCodec.Record(document, layout, withVector: true);

        document[AzureSearchLayout.KeyField]!.GetValue<string>().Should().MatchRegex("^[A-Za-z0-9_-]+$", "a key holds letters, digits, dashes and underscores only");
        document[IndexFields.Id]!.GetValue<string>().Should().Be("c/1+x");
        document[IndexFields.UpdatedAt]!.GetValue<string>().Should().Be("2026-01-02T02:04:05.0000000Z");
        document[IndexFields.Language]!.GetValue<string>().Should().Be("7");
        document[AzureSearchLayout.Leaves(IndexFields.Metadata)]!.AsArray().Select(leaf => leaf!.GetValue<string>())
            .Should().BeEquivalentTo("metadata.author\u001fada", "metadata.year\u001f1843", "metadata.at\u001f2026-01-01T00:00:00Z", "metadata.flag\u001ftrue", "metadata.list\u001f1.5", "metadata.list\u001fx");
        document[AzureSearchLayout.Paths(IndexFields.Metadata)]!.AsArray().Select(path => path!.GetValue<string>())
            .Should().BeEquivalentTo("metadata.author", "metadata.year", "metadata.at", "metadata.flag", "metadata.list");
        document[AzureSearchLayout.Typed(IndexFields.Metadata)]!.AsArray().Should().HaveCount(3, "the year, the list's number and the instant");
        back.Id.Should().Be("c/1+x");
        back.Workspace.Should().Be(record.Workspace);
        back.Dataset.Should().Be(record.Dataset);
        back.Document.Should().Be(record.Document);
        back.Generation.Should().Be(2);
        back.Vector.ToArray().Should().Equal(1f, 0f, 0f, 0f);
        back.Fields[IndexFields.Ordinal].Should().Be(3L);
        back.Fields[IndexFields.Text].Should().Be("太陽光発電 café");
        back.Fields[IndexFields.Tags].Should().BeEquivalentTo(new[] { "a", "b" });
        back.Fields[IndexFields.Pages].Should().BeEquivalentTo(new[] { 4L, 5L });
        back.Fields[IndexFields.Priority].Should().Be(1.0);
        back.Fields[IndexFields.UpdatedAt].Should().Be(instant);
        back.Fields[IndexFields.Metadata].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Which["author"].Should().Be("ada");
        back.Fields[IndexFields.TagFeatures].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Which["featured"].Should().Be(1L);
        back.Fields.Should().NotContainKey(AzureSearchLayout.Leaves(IndexFields.Metadata)).And.NotContainKey(IndexFields.ImageRef);
        AzureSearchCodec.Record(document, layout, withVector: false).Vector.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void A_value_its_field_cannot_hold__and_a_field_the_collection_lacks__are_refused()
    {
        var layout = new AzureSearchLayout(SearchKit.Collection, SearchKit.Spec.Fields);
        IndexRecord With(string field, object? value) => new() { Id = "r", Workspace = TenantId.New(), Dataset = DatasetId.New(), Fields = new Dictionary<string, object?> { [field] = value } };

        FluentActions.Invoking(() => AzureSearchCodec.Document(With(IndexFields.Ordinal, "three"), layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchCodec.Document(With(IndexFields.Priority, double.NaN), layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchCodec.Document(With(IndexFields.UpdatedAt, "soon"), layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchCodec.Document(With("unknown", "x"), layout)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => AzureSearchCodec.Document(With(IndexFields.Metadata, new Dictionary<string, object?> { ["x"] = double.PositiveInfinity }), layout)).Should().Throw<PermanentPortException>();
        AzureSearchCodec.Document(With(IndexFields.UpdatedAt, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)), layout)[IndexFields.UpdatedAt]!.GetValue<string>().Should().Be("2026-01-01T00:00:00.0000000Z");
        AzureSearchCodec.Document(With(IndexFields.UpdatedAt, "2026-01-01T00:00:00+02:00"), layout)[IndexFields.UpdatedAt]!.GetValue<string>().Should().Be("2025-12-31T22:00:00.0000000Z");
        AzureSearchCodec.Document(With(IndexFields.Tags, "one"), layout)[IndexFields.Tags]!.AsArray().Should().ContainSingle();
        AzureSearchCodec.Document(With(IndexFields.Kind, new[] { "first", "second" }), layout)[IndexFields.Kind]!.GetValue<string>().Should().Be("first");
        AzureSearchCodec.Document(With(IndexFields.Metadata, null), layout)[AzureSearchLayout.Leaves(IndexFields.Metadata)]!.AsArray().Should().BeEmpty();
        FluentActions.Invoking(() => AzureSearchCodec.Record(new JsonObject { ["id"] = "x" }, layout, withVector: false)).Should().Throw<PermanentPortException>();
    }
}
