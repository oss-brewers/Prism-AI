using NpgsqlTypes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres.Tests;

[Trait("Category", "Unit")]
public sealed class SqlFilterTranslatorTests
{
    private static (string Sql, SqlParameters Parameters) Translate(Filter? filter)
    {
        var parameters = new SqlParameters();
        return (SqlFilterTranslator.Translate(filter, parameters), parameters);
    }

    private static IEnumerable<object?> Values(SqlParameters parameters) => parameters.All.Select(parameter => parameter.Value);

    [Fact]
    public void No_filter__is_true()
    {
        Translate(null).Sql.Should().Be("TRUE");
        Translate(Filter.And()).Sql.Should().Be("TRUE");
        Translate(Filter.Or()).Sql.Should().Be("FALSE");
    }

    [Fact]
    public void Equals_on_a_field_of_the_document__tests_each_of_its_values_against_a_json_parameter()
    {
        var (sql, parameters) = Translate(Filter.Eq(IndexFields.Kind, "table"));

        sql.Should().Be("EXISTS (SELECT 1 FROM jsonb_array_elements(prismrag_search_values(t.fields #> @p1)) AS v(e) WHERE e = @p0)");
        parameters.All[0].Value.Should().Be("\"table\"");
        parameters.All[0].NpgsqlDbType.Should().Be(NpgsqlDbType.Jsonb);
        parameters.All[1].Value.Should().BeEquivalentTo(new[] { "kind" });
    }

    [Fact]
    public void Equals_on_a_nested_field__reaches_into_the_object_by_its_path()
    {
        var (_, parameters) = Translate(Filter.Eq("metadata.author", "ada"));

        parameters.All[1].Value.Should().BeEquivalentTo(new[] { "metadata", "author" });
    }

    [Theory]
    [InlineData(2L, "2")]
    [InlineData(2.5, "2.5")]
    [InlineData(true, "true")]
    public void Equals__a_number_or_a_boolean__is_compared_as_json(object value, string json)
    {
        FilterValue filterValue = value switch { long integer => integer, double number => number, bool flag => flag, _ => FilterValue.Null };

        Translate(Filter.Eq(IndexFields.Ordinal, filterValue)).Parameters.All[0].Value.Should().Be(json);
    }

    [Fact]
    public void Equals_an_instant__compares_its_stored_text()
    {
        var instant = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1));

        Translate(Filter.Eq(IndexFields.UpdatedAt, instant)).Parameters.All[0].Value.Should().Be("\"2026-01-02T02:04:05.0000000Z\"");
    }

    [Fact]
    public void Equals_null__is_a_field_without_values()
    {
        Translate(Filter.Eq(IndexFields.ImageRef, FilterValue.Null)).Sql.Should().Be("(jsonb_array_length(prismrag_search_values(t.fields #> @p0)) = 0)");
        Translate(Filter.Eq(IndexFields.DocumentId, FilterValue.Null)).Sql.Should().Be("(t.document_id IS NULL)");
    }

    [Fact]
    public void Scope_fields__are_columns_and_an_id_that_is_no_uuid_matches_nothing()
    {
        var dataset = DatasetId.New();

        var (byDataset, parameters) = Translate(Filter.Eq(IndexFields.DatasetId, dataset.ToString()));

        byDataset.Should().Be("coalesce((t.dataset_id = @p0), false)");
        parameters.All[0].Value.Should().Be(dataset.Value);
        Translate(Filter.Eq(IndexFields.DatasetId, "not-a-uuid")).Sql.Should().Be("coalesce((FALSE), false)");
        Translate(Filter.Eq(IndexFields.Id, "c1")).Sql.Should().Be("coalesce((t.id = @p0), false)");
        Translate(Filter.Eq(IndexFields.Generation, 2)).Sql.Should().Be("coalesce((t.generation::double precision = @p0), false)");
        Translate(Filter.Eq(IndexFields.Id, 2)).Sql.Should().Be("coalesce((FALSE), false)", "an id is text");
    }

    [Fact]
    public void In__with_many_values__is_one_array_parameter()
    {
        var values = Enumerable.Range(0, 500).Select(number => (FilterValue)$"c{number}").ToArray();

        var (sql, parameters) = Translate(Filter.In(IndexFields.Kind, values));

        sql.Should().Be("EXISTS (SELECT 1 FROM jsonb_array_elements(prismrag_search_values(t.fields #> @p1)) AS v(e) WHERE e = ANY(@p0))");
        ((string[])parameters.All[0].Value!).Should().HaveCount(500).And.Contain("\"c499\"");
        Translate(Filter.In(IndexFields.Kind)).Sql.Should().Be("FALSE");
        Translate(Filter.In(IndexFields.Kind, "a", FilterValue.Null)).Sql.Should().EndWith("OR jsonb_array_length(prismrag_search_values(t.fields #> @p2)) = 0)");
        Translate(Filter.In(IndexFields.Id, "a", "b")).Sql.Should().Be("coalesce((t.id = @p0 OR t.id = @p1), false)");
        Translate(Filter.In(IndexFields.DocumentId, FilterValue.Null)).Sql.Should().Be("coalesce((t.document_id IS NULL), false)");
        Translate(Filter.In(IndexFields.DocumentId, "nope")).Sql.Should().Be("FALSE");
    }

    [Fact]
    public void Range__compares_by_the_type_of_its_bounds()
    {
        var (numbers, numberParameters) = Translate(Filter.Range(IndexFields.Ordinal, 1, 3, includeFrom: false));
        var (dates, dateParameters) = Translate(Filter.Range(IndexFields.UpdatedAt, to: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var (texts, _) = Translate(Filter.Range(IndexFields.Title, from: "b"));
        var (flags, _) = Translate(Filter.Range(IndexFields.Available, from: false));

        numbers.Should().Contain("(e)::double precision END) > @p0").And.Contain("(e)::double precision END) <= @p1");
        Values(numberParameters).Should().Contain(1.0).And.Contain(3.0);
        dates.Should().Contain("COLLATE \"C\" <= @p0");
        Values(dateParameters).Should().Contain("2026-01-01T00:00:00.0000000Z");
        texts.Should().Contain("COLLATE \"C\" >= @p0");
        flags.Should().Contain("(e)::boolean END) >= @p0");
        Translate(Filter.Range(IndexFields.Ordinal, from: FilterValue.Null)).Sql.Should().Be("FALSE");
        Translate(Filter.Range(IndexFields.Generation, 1, 2)).Sql.Should().Be("coalesce((t.generation IS NOT NULL AND t.generation::double precision >= @p0 AND t.generation::double precision <= @p1), false)");
        Translate(Filter.Range(IndexFields.DatasetId, from: "ds_0")).Sql.Should().Contain("('ds_' || replace(t.dataset_id::text, '-', '')) COLLATE \"C\" >= @p0");
        Translate(Filter.Contains(IndexFields.DocumentId, "doc_")).Sql.Should().Contain("strpos(('doc_' || replace(t.document_id::text, '-', '')), @p0)");
        Translate(Filter.Eq(IndexFields.TenantId, TenantId.New().ToString())).Sql.Should().Be("coalesce((t.tenant_id = @p0), false)");
        Translate(Filter.Eq(IndexFields.DocumentId, IdFactory.System.NewGuid().ToString())).Sql.Should().Be("coalesce((t.document_id = @p0), false)");
        Translate(Filter.Eq(IndexFields.DatasetId, "ds_nope")).Sql.Should().Be("coalesce((FALSE), false)");
        Translate(Filter.Eq(IndexFields.TenantId, "acme.eu-1")).Sql.Should().Be("coalesce((t.tenant_id = @p0), false)", "the tenant is an opaque string, not a uuid");
        Translate(Filter.StartsWith(IndexFields.TenantId, "acme.")).Sql.Should().Contain("t.tenant_id::text").And.NotContain("replace(");
    }

    [Fact]
    public void Text_tests__use_functions_not_patterns()
    {
        Translate(Filter.Contains(IndexFields.SourceUrl, "%_")).Sql.Should().Contain("strpos((e #>> '{}'), @p0) > 0");
        Translate(Filter.StartsWith(IndexFields.SourceUrl, "https")).Sql.Should().Contain("starts_with((e #>> '{}'), @p0)");
        Translate(Filter.EndsWith(IndexFields.SourceUrl, ".html")).Sql.Should().Contain("right((e #>> '{}'), char_length(@p0)) = @p0");
        Translate(Filter.Contains(IndexFields.Id, "c")).Sql.Should().Be("coalesce((strpos(t.id::text, @p0) > 0), false)");
    }

    [Fact]
    public void Exists_not_and_or__compose()
    {
        var (sql, _) = Translate(Filter.Or(
            Filter.And(Filter.Exists(IndexFields.ImageRef), Filter.Not(Filter.Eq(IndexFields.Kind, "table"))),
            Filter.Exists(IndexFields.DocumentId)));

        sql.Should().Be("(((jsonb_array_length(prismrag_search_values(t.fields #> @p0)) > 0) AND (NOT EXISTS (SELECT 1 FROM jsonb_array_elements(prismrag_search_values(t.fields #> @p2)) AS v(e) WHERE e = @p1))) OR (t.document_id IS NOT NULL))");
    }

    [Fact]
    public void An_injection_attempt_in_a_value_or_a_field__stays_a_parameter()
    {
        const string Attack = "x'); DROP TABLE chunks_d4; --";

        var (sql, parameters) = Translate(Filter.Eq(Attack, Attack).OrElse(Filter.Contains(IndexFields.Id, Attack)));

        sql.Should().NotContain("DROP");
        Values(parameters).OfType<string>().Should().Contain(Attack);
    }
}

[Trait("Category", "Unit")]
public sealed class LexicalQueryTranslatorTests
{
    private static readonly CollectionSchema _schema = new(CollectionName.Chunks(4),
        [FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Keyword(IndexFields.Kind)]);

    [Fact]
    public void Weights_and_boosts__are_parameters_of_the_score()
    {
        var parameters = new SqlParameters();

        var translator = LexicalQueryTranslator.Translate(
            new LexicalQuery { Terms = [new WeightedTerm("solar", 5), new WeightedTerm("wind", 1)], Fields = [new FieldBoost(IndexFields.Title, 10), new FieldBoost(IndexFields.Text, 2)] },
            _schema,
            parameters)!;
        var scoring = translator.Scoring();

        scoring.Should().Contain("CASE t.ts_config WHEN 'simple'::regconfig THEN lexq.q0_0 WHEN").And.Contain("ELSE lexq.q0_0 END AS q0");
        scoring.Should().Contain("ts_rank_cd(t.\"tsv_title\", lq.q0, 1)").And.Contain("ts_rank_cd(t.\"tsv_text\", lq.q0, 1)");
        translator.QueryColumns().Should().Contain("plainto_tsquery('english'::regconfig, @p2) AS q0_").And.Contain("plainto_tsquery('simple'::regconfig, @p4) AS q1_0");
        scoring.Should().Contain("@p3 * lr.s0 + @p5 * lr.s1");
        parameters.All.Select(parameter => parameter.Value).Should().Equal(10.0, 2.0, "solar", 5.0, "wind", 1.0);
        translator.Required.Should().Be(1);
        translator.Prefilter().Should().Be("(t.\"tsv_title\" @@ lexq.u OR t.\"tsv_text\" @@ lexq.u)");
    }

    [Fact]
    public void The_union_query__analyses_every_term_with_every_configuration()
    {
        var translator = LexicalQueryTranslator.Translate(new LexicalQuery { Terms = [new WeightedTerm("solar")] }, _schema, new SqlParameters())!;

        var union = translator.UnionQuery();

        union.Should().Contain("plainto_tsquery('simple'::regconfig, @p1)").And.Contain("plainto_tsquery('english'::regconfig, @p1)").And.Contain("plainto_tsquery('german'::regconfig, @p1)");
        union.Split("plainto_tsquery(").Should().HaveCount(TextSearchConfigResolver.Configurations.Count + 1);
    }

    [Fact]
    public void The_union_query__holds_each_analysed_form_once()
    {
        // WP-9.9: ORed as they came, sixteen terms made a query of nearly five hundred branches, most of them the same
        // lexeme, which every record's match evaluated; the load suite's retrieval spent 370 ms in it over 7,200 chunks.
        var translator = LexicalQueryTranslator.Translate(new LexicalQuery { Terms = [new WeightedTerm("solar"), new WeightedTerm("grid")] }, _schema, new SqlParameters())!;

        var union = translator.UnionQuery();

        union.Should().StartWith("SELECT coalesce(string_agg(DISTINCT").And.Contain("FROM unnest(ARRAY[").And.Contain("numnode(q) > 0");
    }

    [Theory]
    [InlineData(0.5, 3, 2)]
    [InlineData(1.0, 3, 3)]
    [InlineData(0.0, 3, 1)]
    public void Minimum_should_match__is_a_count_of_terms(double share, int terms, int required)
    {
        var query = new LexicalQuery { Terms = [.. Enumerable.Range(0, terms).Select(index => new WeightedTerm($"t{index}"))], MinimumShouldMatch = share };

        LexicalQueryTranslator.Translate(query, _schema, new SqlParameters())!.Required.Should().Be(required);
    }

    [Fact]
    public void A_phrase__is_its_terms_in_order_with_each_spread_of_its_slop()
    {
        var exact = LexicalQueryTranslator.Translate(new LexicalQuery { Phrases = [new PhraseTerm(["solar", "panels"])] }, _schema, new SqlParameters())!;
        var loose = LexicalQueryTranslator.Translate(new LexicalQuery { Phrases = [new PhraseTerm(["solar", "roof", "panels"], Slop: 1)] }, _schema, new SqlParameters())!;
        var wide = LexicalQueryTranslator.Translate(new LexicalQuery { Phrases = [new PhraseTerm([.. Enumerable.Range(0, 8).Select(index => $"w{index}")], Slop: 6)] }, _schema, new SqlParameters())!;

        exact.QueryColumns().Should().Contain("(tsquery_phrase(plainto_tsquery('simple'::regconfig, @p1), plainto_tsquery('simple'::regconfig, @p2), 1)) AS r0_0");
        exact.Scoring().Should().Contain("THEN lexq.r0_0");
        var simple = "plainto_tsquery('simple'::regconfig, @p3)";
        loose.QueryColumns().Should().Contain($", 1), {simple}, 1)").And.Contain($", 2), {simple}, 1)").And.Contain($", 1), {simple}, 2)");
        wide.QueryColumns().Should().Contain(", 1), plainto_tsquery", "too many spreads fall back to an even one");
        exact.Required.Should().Be(0);
        exact.Qualifies().Should().Be("ls.matched_terms >= 0 AND (ls.matched_terms > 0 OR ls.matched_phrases > 0)");
        LexicalQueryTranslator.Translate(new LexicalQuery { Phrases = [new PhraseTerm(["solo"])] }, _schema, new SqlParameters())!.QueryColumns().Should().Contain("plainto_tsquery('simple'::regconfig, @p1) AS r0_0");
    }

    [Fact]
    public void Special_characters__go_in_as_parameters_and_raw_text_is_split_into_words()
    {
        var parameters = new SqlParameters();

        var translator = LexicalQueryTranslator.Translate(new LexicalQuery { RawText = "INV-100 & 'café' | !太陽光発電 <-> (x:*)" }, _schema, parameters)!;

        translator.Scoring().Should().NotContain("café").And.NotContain("INV");
        parameters.All.Select(parameter => parameter.Value).OfType<string>().Should().Equal("inv", "100", "café", "太陽光発電", "x");
        LexicalQueryTranslator.Words("Ünïcödé naïve été").Should().Equal("ünïcödé", "naïve", "été");
    }

    [Fact]
    public void An_empty_query_or_no_text_field__has_no_lexical_leg()
    {
        LexicalQueryTranslator.Translate(new LexicalQuery { RawText = " - , " }, _schema, new SqlParameters()).Should().BeNull();
        LexicalQueryTranslator.Translate(new LexicalQuery { Terms = [new WeightedTerm(" ")] }, _schema, new SqlParameters()).Should().BeNull();
        LexicalQueryTranslator.Translate(new LexicalQuery { Terms = [new WeightedTerm("x")], Fields = [new FieldBoost(IndexFields.Kind)] }, _schema, new SqlParameters()).Should().BeNull();
    }

    [Fact]
    public void Highlighting__ors_every_term_of_the_query()
    {
        var translator = LexicalQueryTranslator.Translate(new LexicalQuery { Terms = [new WeightedTerm("a")], Phrases = [new PhraseTerm(["b", "c"])] }, _schema, new SqlParameters())!;

        translator.HighlightQuery("t").Should().Be("(plainto_tsquery(t.ts_config, @p1) || plainto_tsquery(t.ts_config, @p3) || plainto_tsquery(t.ts_config, @p4))");
    }
}

[Trait("Category", "Unit")]
public sealed class HybridSqlBuilderTests
{
    private static readonly CollectionSchema _schema = new(CollectionName.Chunks(4),
        [FieldSpec.Text(IndexFields.Text), FieldSpec.Text(IndexFields.Title), FieldSpec.Keyword(IndexFields.Kind), FieldSpec.DenseVector(IndexFields.Vector, 4)]);

    private static readonly IndexScope _scope = new(TenantId.New(), DatasetId.New());

    private static readonly LexicalQuery _lexical = new() { Terms = [new WeightedTerm("solar")] };

    private static readonly DenseQuery _dense = new(new float[] { 1, 0, 0, 0 }, K: 5);

    private static SearchStatement Build(SearchRequest request) => HybridSqlBuilder.Build(request, _schema, "postgres");

    [Fact]
    public void Weighted_sum__normalises_each_leg_by_its_range_and_adds_the_weighted_parts()
    {
        var statement = Build(new SearchRequest(_scope) { Lexical = _lexical, Dense = _dense });

        statement.Sql.Should().Contain("lexq AS (SELECT (").And.Contain("lexical AS (").And.Contain("dense AS (");
        statement.Sql.Should().Contain("coalesce((score - min(score) OVER ()) / nullif(max(score) OVER () - min(score) OVER (), 0), 1.0) AS n FROM lexical");
        statement.Sql.Should().Contain("FULL JOIN (").And.Contain("ORDER BY score DESC, t.id");
        statement.Sql.Should().Contain("ORDER BY t.embedding <=> CAST(").And.Contain("1 - (t.embedding <=> CAST(");
        statement.Sql.Should().Contain("AND t.available");
        statement.Parameters.All.Select(parameter => parameter.Value).Should().Contain(0.7).And.Contain(0.3);
    }

    [Fact]
    public void Reciprocal_rank__divides_each_weight_by_the_rank_constant_plus_the_rank()
    {
        var statement = Build(new SearchRequest(_scope) { Lexical = _lexical, Dense = _dense, Fusion = FusionSpec.ReciprocalRank(60) });

        statement.Sql.Should().Contain("+ row_number() OVER (ORDER BY score DESC, id))::double precision AS n FROM lexical").And.Contain(" / l.n").And.Contain(" / d.n");
        statement.Parameters.All.Select(parameter => parameter.Value).Should().Contain(60);
    }

    [Fact]
    public void One_leg__is_returned_as_it_ranks()
    {
        var lexical = Build(new SearchRequest(_scope) { Lexical = _lexical });
        var dense = Build(new SearchRequest(_scope) { Dense = _dense with { MinimumSimilarity = 0.5 }, IncludeUnavailable = true });

        lexical.Sql.Should().Contain("candidates AS (SELECT id, score, score AS lexical_score").And.NotContain("dense AS (");
        dense.Sql.Should().Contain("candidates AS (SELECT id, score, NULL::double precision AS lexical_score, score AS dense_score").And.NotContain("lexical AS (");
        dense.Sql.Should().Contain("WHERE d.score >= ").And.NotContain("AND t.available");
    }

    [Fact]
    public void Rank_features__add_the_priority_and_the_tag_features()
    {
        var statement = Build(new SearchRequest(_scope)
        {
            Lexical = _lexical,
            RankFeatures = new RankFeatures { PriorityWeight = 2, TagWeights = new Dictionary<string, double> { ["featured"] = 3 } },
        });
        var plain = Build(new SearchRequest(_scope) { Lexical = _lexical, RankFeatures = new RankFeatures { PriorityWeight = 2 } });

        statement.Sql.Should().Contain("(t.fields -> 'priority')::double precision").And.Contain("(t.fields #> @");
        statement.Parameters.All.Select(parameter => parameter.Value).Should().ContainEquivalentOf(new[] { IndexFields.TagFeatures, "featured" });
        plain.Sql.Should().NotContain("t.fields #> @");
        Build(new SearchRequest(_scope) { Lexical = _lexical }).Sql.Should().Contain("(c.score + 0)::double precision AS score");
    }

    [Fact]
    public void A_regular_expression_alone__returns_its_matches_in_reading_order()
    {
        var statement = Build(new SearchRequest(_scope) { Regex = new RegexQuery(@"INV-\d+") });
        var caseSensitive = Build(new SearchRequest(_scope) { Regex = new RegexQuery("x", IndexFields.Id, IgnoreCase: false), Lexical = _lexical });

        statement.Sql.Should().Contain(" ~* ").And.Contain("row_number() OVER (ORDER BY t.document_id NULLS FIRST").And.Contain("ORDER BY c.position");
        caseSensitive.Sql.Should().Contain("coalesce(t.id ~ ");
    }

    [Fact]
    public void Highlights__come_after_the_fixed_columns_for_each_text_field_asked_for()
    {
        var statement = Build(new SearchRequest(_scope) { Lexical = _lexical, Highlight = new HighlightSpec { Fields = [IndexFields.Text, IndexFields.Kind, IndexFields.Title], PreTag = "<\"b\">" } });
        var options = (string)statement.Parameters.All.Single(parameter => parameter.Value is string text && text.StartsWith("StartSel", StringComparison.Ordinal)).Value!;

        statement.HighlightFields.Should().Equal(IndexFields.Text, IndexFields.Title);
        statement.Sql.Should().Contain("ts_headline(t.ts_config, prismrag_search_text(t.fields -> @");
        options.Should().StartWith("StartSel=\"<b>\", StopSel=\"</em>\", MaxWords=33, MinWords=8, MaxFragments=3");
        Build(new SearchRequest(_scope) { Dense = _dense, Highlight = new HighlightSpec() }).HighlightFields.Should().BeEmpty("nothing to highlight without terms");
    }

    [Fact]
    public void Vectors_are_read_only_when_asked_for__and_a_wrong_vector_is_refused()
    {
        Build(new SearchRequest(_scope) { Dense = _dense, Fields = FieldSelection.All }).Sql.Should().Contain("t.embedding::real[]");
        Build(new SearchRequest(_scope) { Dense = _dense }).Sql.Should().Contain("NULL::real[]");

        var wrong = () => Build(new SearchRequest(_scope) { Dense = new DenseQuery(new float[] { 1, 0 }) });
        var none = () => HybridSqlBuilder.Build(new SearchRequest(_scope) { Dense = _dense }, new CollectionSchema(CollectionName.Chunks(4), [FieldSpec.Text(IndexFields.Text)]), "postgres");
        var strategy = () => Build(new SearchRequest(_scope) { Lexical = _lexical, Dense = _dense, Fusion = FusionSpec.Custom("mine") });

        wrong.Should().Throw<PermanentPortException>().WithMessage("*2 dimensions*");
        none.Should().Throw<PermanentPortException>().WithMessage("*no vector*");
        strategy.Should().Throw<CapabilityNotSupportedException>();
    }

    [Theory]
    [InlineData(VectorMetric.DotProduct, "<#>")]
    [InlineData(VectorMetric.Euclidean, "<->")]
    public void Other_metrics__use_their_operators(VectorMetric metric, string distance)
    {
        var schema = new CollectionSchema(CollectionName.Chunks(4), [FieldSpec.DenseVector(IndexFields.Vector, 4, metric)]);

        HybridSqlBuilder.Build(new SearchRequest(_scope) { Dense = _dense }, schema, "postgres").Sql.Should().Contain($"-(t.embedding {distance} CAST(");
    }

    [Fact]
    public void A_lexical_query_that_can_match_nothing__is_an_empty_leg()
    {
        Build(new SearchRequest(_scope) { Lexical = new LexicalQuery { RawText = "--" } }).Sql.Should().Contain("WHERE FALSE");
    }
}
