using System.Text.Json;
using Grpc.Core;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.SharedKernel.Ids;
using Qdrant.Client.Grpc;
using PortFilter = PrismRag.Abstractions.Search.Filter;
using QdrantValue = Qdrant.Client.Grpc.Value;

namespace PrismRag.Plugins.Search.Qdrant.Tests;

[Trait("Category", "Unit")]
public sealed class QdrantFilterTranslatorTests
{
    private static Condition Only(PortFilter filter)
    {
        var translated = QdrantFilterTranslator.Translate(filter);
        translated.Conditions.Must.Should().ContainSingle();
        return translated.Conditions.Must[0];
    }

    [Fact]
    public void No_filter__is_no_condition_and_exact()
    {
        var translated = QdrantFilterTranslator.Translate(null);

        translated.IsExact.Should().BeTrue();
        translated.Conditions.Must.Should().BeEmpty();
    }

    [Fact]
    public void Equality__is_a_keyword__a_boolean__a_range_of_one_number_or_instant__or_emptiness_for_null()
    {
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Only(PortFilter.Eq(IndexFields.Kind, "table")).Field.Match.Keyword.Should().Be("table");
        Only(PortFilter.Eq(IndexFields.Available, false)).Field.Match.Boolean.Should().BeFalse();
        var number = Only(PortFilter.Eq(IndexFields.Ordinal, 2)).Field.Range;
        (number.Gte, number.Lte).Should().Be((2, 2));
        Only(PortFilter.Eq(IndexFields.Priority, 0.5)).Field.Range.Gte.Should().Be(0.5);
        var instant = Only(PortFilter.Eq(IndexFields.UpdatedAt, day)).Field.DatetimeRange;
        instant.Gte.ToDateTime().Should().Be(day.UtcDateTime);
        instant.Lte.ToDateTime().Should().Be(day.UtcDateTime);
        Only(PortFilter.Eq("x", (string?)null)).IsEmpty.Key.Should().Be("x");
        Only(PortFilter.Eq("metadata.author", "ada")).Field.Key.Should().Be("metadata.author");
    }

    [Fact]
    public void A_scope_id__is_compared_in_the_spelling_it_is_stored_in()
    {
        var id = Guid.CreateVersion7();

        Only(PortFilter.Eq(IndexFields.DocumentId, id.ToString("N").ToUpperInvariant())).Field.Match.Keyword.Should().Be(id.ToString("D"));
        Only(PortFilter.In(IndexFields.DatasetId, id.ToString("B"))).Filter.Should.Single().Field.Match.Keywords.Strings.Should().Equal(id.ToString("D"));
        Only(PortFilter.Eq(IndexFields.Kind, id.ToString("N"))).Field.Match.Keyword.Should().Be(id.ToString("N"), "only a scope id is respelled");
    }

    [Fact]
    public void A_scope_id_written_as_the_platform_writes_it__is_compared_in_the_spelling_it_is_stored_in()
    {
        // Found by the chaos suite of WP-9.9: retrieval restricted to documents passes DocumentId.ToString(), doc_ and 32
        // hexadecimal digits, which was compared as it was and matched no point.
        var id = Guid.CreateVersion7();

        Only(PortFilter.Eq(IndexFields.DocumentId, DocumentId.FromGuid(id).ToString())).Field.Match.Keyword.Should().Be(id.ToString("D"));
        Only(PortFilter.In(IndexFields.DocumentId, DocumentId.FromGuid(id).ToString())).Filter.Should.Single().Field.Match.Keywords.Strings.Should().Equal(id.ToString("D"));
        Only(PortFilter.In(IndexFields.DatasetId, DatasetId.FromGuid(id).ToString())).Filter.Should.Single().Field.Match.Keywords.Strings.Should().Equal(id.ToString("D"));
        Only(PortFilter.Eq(IndexFields.DocumentId, DatasetId.FromGuid(id).ToString())).Field.Match.Keyword.Should().Be(DatasetId.FromGuid(id).ToString(), "the id of another kind names no document");
    }

    [Fact]
    public void A_text_test_on_a_scope_id__is_widened_and_tested_on_the_records_read_back()
    {
        var translated = QdrantFilterTranslator.Translate(PortFilter.StartsWith(IndexFields.DocumentId, "doc_"));
        var negated = QdrantFilterTranslator.Translate(PortFilter.Not(PortFilter.Contains(IndexFields.DatasetId, "ds_")));

        translated.IsExact.Should().BeFalse("the store keeps the id in another spelling than the one the test is written against");
        negated.IsExact.Should().BeFalse();
    }

    [Fact]
    public void Membership__is_one_condition_for_the_texts_and_one_per_other_value__and_none_matches_nothing()
    {
        var mixed = Only(PortFilter.In(IndexFields.Ordinal, "a", "b", 3, true)).Filter.Should;

        mixed.Should().HaveCount(3);
        mixed[0].Field.Match.Keywords.Strings.Should().Equal("a", "b");
        mixed[1].Field.Range.Gte.Should().Be(3);
        mixed[2].Field.Match.Boolean.Should().BeTrue();
        Only(PortFilter.In(IndexFields.Kind)).HasId.HasId.Should().BeEmpty();
    }

    [Fact]
    public void A_range__is_numeric_or_of_instants__bounds_open_or_closed__and_over_text_is_widened()
    {
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var closed = Only(PortFilter.Range(IndexFields.Ordinal, 1, 3)).Field.Range;
        (closed.HasGte, closed.HasLte, closed.HasGt, closed.HasLt).Should().Be((true, true, false, false));
        var open = Only(PortFilter.Range(IndexFields.Ordinal, 1, 3, includeFrom: false, includeTo: false)).Field.Range;
        (open.Gt, open.Lt).Should().Be((1, 3));
        var dates = Only(PortFilter.Range(IndexFields.UpdatedAt, day, day.AddDays(1), includeFrom: false, includeTo: false)).Field.DatetimeRange;
        dates.Gt.ToDateTime().Should().Be(day.UtcDateTime);
        dates.Lt.ToDateTime().Should().Be(day.AddDays(1).UtcDateTime);
        Only(PortFilter.Range(IndexFields.UpdatedAt, to: day)).Field.DatetimeRange.Lte.ToDateTime().Should().Be(day.UtcDateTime);
        Only(PortFilter.Range(IndexFields.Ordinal)).Filter.MustNot.Single().IsEmpty.Key.Should().Be(IndexFields.Ordinal);

        var text = QdrantFilterTranslator.Translate(PortFilter.Range(IndexFields.Kind, "a", "m"));
        text.IsExact.Should().BeFalse();
        text.Conditions.Must.Single().Filter.Must.Should().BeEmpty("everything is selected, and the records are tested again");
        var negated = QdrantFilterTranslator.Translate(PortFilter.Not(PortFilter.Range(IndexFields.Kind, "a", 3)));
        negated.Conditions.Must.Single().Filter.MustNot.Single().HasId.HasId.Should().BeEmpty("under a negation the widened test selects nothing");
    }

    [Fact]
    public void Text_tests__are_Qdrants_substring_and_prefix__and_a_suffix_is_a_substring_tested_again()
    {
        Only(PortFilter.Contains(IndexFields.SourceUrl, "/x/")).Field.Match.Substring.Should().Be("/x/");
        Only(PortFilter.StartsWith(IndexFields.SourceUrl, "https://")).Field.Match.Prefix.Should().Be("https://");

        var suffix = QdrantFilterTranslator.Translate(PortFilter.EndsWith(IndexFields.SourceUrl, ".html"));
        suffix.IsExact.Should().BeFalse();
        suffix.Conditions.Must.Single().Field.Match.Substring.Should().Be(".html");
        var notSuffix = QdrantFilterTranslator.Translate(PortFilter.EndsWith(IndexFields.SourceUrl, ".html").Negate());
        notSuffix.Conditions.Must.Single().Filter.MustNot.Single().HasId.HasId.Should().BeEmpty();
        QdrantFilterTranslator.Translate(PortFilter.Not(PortFilter.Not(PortFilter.EndsWith("u", "x")))).Conditions.Must.Single().Filter.MustNot.Single().Filter.MustNot.Single().Field.Match.Substring.Should().Be("x");
    }

    [Fact]
    public void Logic__nests_as_must_should_and_must_not__and_an_empty_disjunction_matches_nothing()
    {
        var tree = Only(PortFilter.Or(
            PortFilter.And(PortFilter.Eq(IndexFields.Kind, "chunk"), PortFilter.Exists(IndexFields.ImageRef)),
            PortFilter.Not(PortFilter.Eq(IndexFields.Title, "Wind"))));

        tree.Filter.Should.Should().HaveCount(2);
        tree.Filter.Should[0].Filter.Must.Should().HaveCount(2);
        tree.Filter.Should[0].Filter.Must[1].Filter.MustNot.Single().IsEmpty.Key.Should().Be(IndexFields.ImageRef);
        tree.Filter.Should[1].Filter.MustNot.Single().Field.Match.Keyword.Should().Be("Wind");
        Only(PortFilter.Or()).HasId.HasId.Should().BeEmpty();
        Only(PortFilter.And()).Filter.Must.Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class RecordFilterTests
{
    private static readonly IndexRecord _record = new()
    {
        Id = "r1",
        Workspace = new TenantId("acme.eu-1"),
        Dataset = DatasetId.New(),
        Document = DocumentId.New(),
        Generation = 3,
        Fields = new Dictionary<string, object?>
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Tags] = new[] { "a", "b" },
            [IndexFields.Ordinal] = 4L,
            [IndexFields.Priority] = 0.5,
            [IndexFields.Available] = true,
            [IndexFields.UpdatedAt] = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = "ada", ["inner"] = new Dictionary<string, object?> { ["x"] = 1L } },
            [IndexFields.SourceUrl] = "https://example.org/c1.html",
            ["nothing"] = null,
        },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_test__holds_as_the_port_defines_it(string name, PortFilter filter, bool expected)
    {
        RecordFilter.Matches(filter, _record).Should().Be(expected, name);
    }

    public static TheoryData<string, PortFilter, bool> Cases()
    {
        var day = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        return new()
        {
            { "eq", PortFilter.Eq(IndexFields.Kind, "chunk"), true },
            { "eq array", PortFilter.Eq(IndexFields.Tags, "b"), true },
            { "eq number", PortFilter.Eq(IndexFields.Ordinal, 4.0), true },
            { "eq null on missing", PortFilter.Eq("missing", (string?)null), true },
            { "eq null on null", PortFilter.Eq("nothing", (string?)null), true },
            { "eq null on value", PortFilter.Eq(IndexFields.Kind, (string?)null), false },
            { "eq nested", PortFilter.Eq("metadata.inner.x", 1), true },
            { "eq nested missing", PortFilter.Eq("metadata.none.x", 1), false },
            { "eq id", PortFilter.Eq(IndexFields.Id, "r1"), true },
            { "eq generation", PortFilter.Eq(IndexFields.Generation, 3), true },
            { "eq document", PortFilter.Eq(IndexFields.DocumentId, _record.Document!.Value.Value.ToString()), true },
            { "eq document as the platform writes it", PortFilter.Eq(IndexFields.DocumentId, _record.Document!.Value.ToString()), true },
            { "in dataset as the platform writes it", PortFilter.In(IndexFields.DatasetId, "ds_x", _record.Dataset.ToString()), true },
            { "starts document", PortFilter.StartsWith(IndexFields.DocumentId, "doc_"), true },
            { "eq document of another", PortFilter.Eq(IndexFields.DocumentId, DocumentId.New().ToString()), false },
            { "eq dataset", PortFilter.Eq(IndexFields.DatasetId, _record.Dataset.Value.ToString()), true },
            { "eq tenant of another", PortFilter.Eq(IndexFields.TenantId, "x"), false },
            { "eq tenant", PortFilter.Eq(IndexFields.TenantId, "acme.eu-1"), true },
            { "starts tenant", PortFilter.StartsWith(IndexFields.TenantId, "acme."), true },
            { "eq bool", PortFilter.Eq(IndexFields.Available, true), true },
            { "eq mixed kinds", PortFilter.Eq(IndexFields.Kind, 1), false },
            { "in", PortFilter.In(IndexFields.Kind, "table", "chunk"), true },
            { "range", PortFilter.Range(IndexFields.Ordinal, 4, 5, includeFrom: true), true },
            { "range exclusive", PortFilter.Range(IndexFields.Ordinal, 4, includeFrom: false), false },
            { "range upper exclusive", PortFilter.Range(IndexFields.Ordinal, to: 4, includeTo: false), false },
            { "range dates", PortFilter.Range(IndexFields.UpdatedAt, day, day), true },
            { "range incomparable", PortFilter.Range(IndexFields.Kind, 1), false },
            { "range text", PortFilter.Range(IndexFields.Kind, "a", "d"), true },
            { "contains", PortFilter.Contains(IndexFields.SourceUrl, "example"), true },
            { "starts", PortFilter.StartsWith(IndexFields.SourceUrl, "https"), true },
            { "ends", PortFilter.EndsWith(IndexFields.SourceUrl, ".html"), true },
            { "exists", PortFilter.Exists(IndexFields.Metadata), true },
            { "exists null", PortFilter.Exists("nothing"), false },
            { "and", PortFilter.And(PortFilter.Exists(IndexFields.Kind), PortFilter.Exists("missing")), false },
            { "or", PortFilter.Or(PortFilter.Exists("missing"), PortFilter.Exists(IndexFields.Kind)), true },
            { "not", PortFilter.Not(PortFilter.Exists("missing")), true },
        };
    }

    [Fact]
    public void Values__compare_across_kinds_where_they_can()
    {
        RecordFilter.Compare(1, 2.5).Should().BeNegative();
        RecordFilter.Compare(1.5f, 1.5m).Should().Be(0);
        RecordFilter.Compare(true, false).Should().BePositive();
        RecordFilter.Compare("2026-01-02T00:00:00.0000000Z", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).Should().BePositive();
        RecordFilter.Compare("x", 1).Should().BeNull();
        RecordFilter.Matches(null, _record).Should().BeTrue();
    }
}

[Trait("Category", "Unit")]
public sealed class PayloadCodecTests
{
    [Fact]
    public void Values__survive_the_round_trip_with_their_field_types()
    {
        var instant = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)).AddTicks(1234);
        object?[] values =
        [
            null, "text", true, 7, 7u, (short)7, ulong.MaxValue, 5UL, 1.5f, 2.5m, instant, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            Guid.Empty, JsonElement.Parse("""{"a":[1,2.5,"x",true,null,{"b":false}]}"""), new Dictionary<string, object?> { ["k"] = 1 },
            new Dictionary<string, object?> { ["k"] = 2 }.AsReadOnly(), new System.Collections.Hashtable { ["h"] = "v" }, new[] { 1, 2 }, TimeSpan.FromSeconds(1),
        ];

        var encoded = values.Select(PayloadCodec.Encode).ToList();

        encoded[0].KindCase.Should().Be(QdrantValue.KindOneofCase.NullValue);
        PayloadCodec.Decode(encoded[1], null).Should().Be("text");
        PayloadCodec.Decode(encoded[2], null).Should().Be(true);
        PayloadCodec.Decode(encoded[3], null).Should().Be(7L);
        PayloadCodec.Decode(encoded[6], null).Should().Be((double)ulong.MaxValue);
        PayloadCodec.Decode(encoded[7], null).Should().Be(5L);
        PayloadCodec.Decode(encoded[8], null).Should().Be(1.5);
        PayloadCodec.Decode(encoded[10], FieldSpec.DateTime(IndexFields.UpdatedAt)).Should().Be(instant);
        PayloadCodec.Decode(encoded[10], null).Should().Be("2026-03-04T03:06:07.0001234Z");
        PayloadCodec.Decode(encoded[11], null).Should().Be("2026-01-01T00:00:00.0000000Z");
        PayloadCodec.Decode(encoded[12], null).Should().Be(Guid.Empty.ToString());
        var json = PayloadCodec.Decode(encoded[13], FieldSpec.Json(IndexFields.Metadata)).Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Subject;
        json["a"].Should().BeEquivalentTo(new object?[] { 1L, 2.5, "x", true, null, new Dictionary<string, object?> { ["b"] = false } });
        PayloadCodec.Decode(encoded[14], null).Should().BeEquivalentTo(new Dictionary<string, object?> { ["k"] = 1L });
        PayloadCodec.Decode(encoded[15], null).Should().BeEquivalentTo(new Dictionary<string, object?> { ["k"] = 2L });
        PayloadCodec.Decode(encoded[16], null).Should().BeEquivalentTo(new Dictionary<string, object?> { ["h"] = "v" });
        PayloadCodec.Decode(encoded[17], FieldSpec.Integer(IndexFields.Pages, isArray: true)).Should().BeEquivalentTo(new[] { 1L, 2L });
        PayloadCodec.Decode(encoded[17], FieldSpec.Keyword(IndexFields.Tags, isArray: true)).Should().BeEquivalentTo(new[] { "1", "2" });
        PayloadCodec.Decode(encoded[17], FieldSpec.Float(IndexFields.Priority)).Should().BeEquivalentTo(new object[] { 1.0, 2.0 });
        PayloadCodec.Decode(encoded[18], null).Should().Be("00:00:01");
        PayloadCodec.Decode(PayloadCodec.Encode(3L), FieldSpec.Float(IndexFields.Priority)).Should().Be(3.0);
        PayloadCodec.Decode(PayloadCodec.Encode(3.0), FieldSpec.Integer(IndexFields.Ordinal)).Should().Be(3L);
        PayloadCodec.Decode(PayloadCodec.Encode(new[] { 1.5, 2.0 }), FieldSpec.Integer(IndexFields.Pages, isArray: true)).Should().BeEquivalentTo(new[] { 1L, 2L });
        PayloadCodec.Decode(PayloadCodec.Encode(new object?[] { "a", 1 }), FieldSpec.Keyword(IndexFields.Tags, isArray: true)).Should().BeEquivalentTo(new[] { "a", "1" });
        PayloadCodec.Decode(new QdrantValue(), null).Should().BeNull();
    }

    [Fact]
    public void A_number_json_cannot_hold__is_refused__and_facet_values_keep_their_kind()
    {
        var act = () => PayloadCodec.Encode(double.PositiveInfinity);

        act.Should().Throw<PermanentPortException>();
        PayloadCodec.ToFilterValue("x").Should().Be((FilterValue)"x");
        PayloadCodec.ToFilterValue(true).Should().Be((FilterValue)true);
        PayloadCodec.ToFilterValue(2L).Should().Be((FilterValue)2L);
        PayloadCodec.ToFilterValue(2.5).Should().Be((FilterValue)2.5);
        PayloadCodec.ToFilterValue(DateTimeOffset.UnixEpoch).Should().Be((FilterValue)DateTimeOffset.UnixEpoch);
        PayloadCodec.ToFilterValue(new[] { 1 }).Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class LexicalEncoderTests
{
    private static readonly LexicalEncoder _encoder = new([new StandardTextAnalyzer()], ["en", "DE-at", "  "]);

    [Fact]
    public void A_language__is_kept_apart_when_it_is_listed__and_any_other_is_undetermined()
    {
        _encoder.Languages.Should().Equal("en", "de", "und");
        _encoder.KeyOf("en-GB").Should().Be("en");
        _encoder.KeyOf("de").Should().Be("de");
        _encoder.KeyOf("fr").Should().Be("und");
        _encoder.KeyOf(null).Should().Be("und");
        _encoder.KeyOf(3).Should().Be("und");
    }

    [Fact]
    public void A_record__is_weighted_by_occurrences_over_one_plus_the_log_of_its_length__in_its_language()
    {
        var vector = _encoder.Encode(
            new Dictionary<string, object?> { [IndexFields.Text] = "solar panels solar", [IndexFields.Title] = new[] { "Panels", "" }, [IndexFields.Language] = "en", ["other"] = 1 },
            [IndexFields.Text, IndexFields.Title, "other", "missing"]);

        var solar = Array.IndexOf(vector.Indices, LexicalEncoder.Index(IndexFields.Text, "en", "solar"));
        var panel = Array.IndexOf(vector.Indices, LexicalEncoder.Index(IndexFields.Title, "en", "panel"));
        vector.Values[solar].Should().BeApproximately((float)(2 / (1 + Math.Log(3))), 1e-6f);
        vector.Values[panel].Should().BeApproximately(1f, 1e-6f);
        vector.Indices.Should().BeInAscendingOrder();
        _encoder.Encode(new Dictionary<string, object?>(), [IndexFields.Text]).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void A_query_term__is_searched_in_every_language__each_form_over_every_field_with_its_boost()
    {
        var term = _encoder.Term("Homes", 2, [new FieldBoost(IndexFields.Text), new FieldBoost(IndexFields.Title, 3)]);

        term.Entries.Should().Contain((LexicalEncoder.Index(IndexFields.Text, "en", "home"), 2f));
        term.Entries.Should().Contain((LexicalEncoder.Index(IndexFields.Title, "en", "home"), 6f));
        term.Entries.Should().Contain((LexicalEncoder.Index(IndexFields.Text, "und", "homes"), 2f));
        _encoder.Term("   ", 1, [new FieldBoost(IndexFields.Text)]).Entries.Should().BeEmpty();
    }

    [Fact]
    public void A_phrase__matches_its_terms_in_order_within_its_slop()
    {
        var record = new IndexRecord
        {
            Id = "p",
            Workspace = TenantId.New(),
            Dataset = DatasetId.New(),
            Fields = new Dictionary<string, object?> { [IndexFields.Text] = "solar roof panels and more", [IndexFields.Title] = new[] { "x", "wind farms" }, [IndexFields.Language] = "en" },
        };
        FieldBoost[] text = [new(IndexFields.Text)];

        _encoder.HasPhrase(record, new PhraseTerm(["solar", "panels"]), text).Should().BeFalse();
        _encoder.HasPhrase(record, new PhraseTerm(["solar", "panels"], Slop: 1), text).Should().BeTrue();
        _encoder.HasPhrase(record, new PhraseTerm(["panels", "solar"], Slop: 5), text).Should().BeFalse("the terms keep their order");
        _encoder.HasPhrase(record, new PhraseTerm(["solar", "roof", "more"], Slop: 2), text).Should().BeTrue();
        _encoder.HasPhrase(record, new PhraseTerm(["solar", "roof", "more"], Slop: 1), text).Should().BeFalse();
        _encoder.HasPhrase(record, new PhraseTerm(["wind", "farms"]), [new(IndexFields.Title)]).Should().BeTrue();
        _encoder.HasPhrase(record, new PhraseTerm(["   "]), text).Should().BeFalse();
        _encoder.HasPhrase(record, new PhraseTerm(["solar"], Slop: -1), [new("missing")]).Should().BeFalse();
    }

    [Fact]
    public void Raw_text__is_its_words_folded_to_lower_case_each_once()
    {
        LexicalEncoder.Words("Café, café — naïve! 2024").Should().Equal("café", "naïve", "2024");
        LexicalEncoder.Words("").Should().BeEmpty();
    }

    [Fact]
    public void Without_an_analyser_for_every_language__analysis_names_the_plugin_to_enable()
    {
        var encoder = new LexicalEncoder([], ["en"]);

        var act = () => encoder.Forms("x", "en");

        act.Should().Throw<InvalidOperationException>().WithMessage("*analysis.standard*");
    }
}

[Trait("Category", "Unit")]
public sealed class CollectionLayoutTests
{
    [Fact]
    public void Fields__read_back_from_the_metadata_as_they_went_in__and_extending_adds_only_what_is_missing()
    {
        FieldSpec[] fields =
        [
            FieldSpec.Keyword("k", isArray: true), FieldSpec.Text("t", "de"), FieldSpec.Integer("i"), FieldSpec.Float("f"), FieldSpec.Boolean("b"),
            FieldSpec.DateTime("d"), FieldSpec.DenseVector("vector", 3, VectorMetric.DotProduct), FieldSpec.SparseVector("s"), FieldSpec.Json("j"),
        ];
        var layout = new CollectionLayout(CollectionName.Chunks(3), fields);

        var read = CollectionLayout.Read(CollectionName.Chunks(3), layout.Serialise());

        read.Fields.Should().Equal(fields);
        read.Vector!.Metric.Should().Be(VectorMetric.DotProduct);
        read.TextFields.Should().Equal("t");
        read.IsText("t").Should().BeTrue();
        read.IsText("k").Should().BeFalse();
        read.Extend(new CollectionSpec(CollectionName.Chunks(3), [FieldSpec.Keyword("k")])).Should().BeSameAs(read);
        read.Extend(new CollectionSpec(CollectionName.Chunks(3), [FieldSpec.Integer("k"), FieldSpec.Keyword("new")])).Fields.Select(field => field.Name).Should().EndWith(["j", "new"]);
        new CollectionLayout(CollectionName.Chunks(3), [FieldSpec.DenseVector("other", 3)]).Vector!.Name.Should().Be("other");
        new CollectionLayout(CollectionName.Chunks(3), [FieldSpec.Keyword("k")]).Vector.Should().BeNull();
        CollectionLayout.Read(CollectionName.Chunks(3), "null").Fields.Should().BeEmpty();
    }

    [Fact]
    public void A_point_id__is_the_same_for_the_same_record__and_differs_between_tenants()
    {
        var workspace = TenantId.New();

        var id = CollectionLayout.PointId(workspace, "c1");

        CollectionLayout.PointId(workspace, "c1").Should().Be(id);
        CollectionLayout.PointId(TenantId.New(), "c1").Should().NotBe(id);
        CollectionLayout.PointId(workspace, "c2").Should().NotBe(id);
        id.Version.Should().Be(8);
        CollectionLayout.PointId(workspace, new string('é', 500)).Should().NotBeEmpty();
        CollectionLayout.PointId(new TenantId("a"), "bc").Should().NotBe(CollectionLayout.PointId(new TenantId("ab"), "c"), "the tenant and the id are kept apart");
        CollectionLayout.PointId(new TenantId(new string('t', TenantId.MaximumLength)), "c1").Version.Should().Be(8);
    }
}

[Trait("Category", "Unit")]
public sealed class QdrantErrorTests
{
    [Theory]
    [InlineData(StatusCode.Unavailable, typeof(TransientPortException))]
    [InlineData(StatusCode.ResourceExhausted, typeof(TransientPortException))]
    [InlineData(StatusCode.Internal, typeof(TransientPortException))]
    [InlineData(StatusCode.DeadlineExceeded, typeof(TimeoutPortException))]
    [InlineData(StatusCode.Unauthenticated, typeof(AuthenticationPortException))]
    [InlineData(StatusCode.PermissionDenied, typeof(AuthenticationPortException))]
    [InlineData(StatusCode.NotFound, typeof(PermanentPortException))]
    [InlineData(StatusCode.InvalidArgument, typeof(PermanentPortException))]
    public async Task A_refused_call__becomes_the_ports_exception(StatusCode code, Type expected)
    {
        var failure = new RpcException(new Status(code, "said no"));

        var act = () => QdrantSearchIndexProvider.CallAsync(() => Task.FromException(failure), CancellationToken.None);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(expected).And.Subject.As<Exception>().InnerException.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task An_answer_larger_than_the_client_takes__is_permanent__while_an_exhausted_server_is_transient()
    {
        var tooLarge = new RpcException(new Status(StatusCode.ResourceExhausted, "Received message exceeds the maximum configured message size."));
        var exhausted = new RpcException(new Status(StatusCode.ResourceExhausted, "too many requests"));

        var large = () => QdrantSearchIndexProvider.CallAsync(() => Task.FromException(tooLarge), CancellationToken.None);
        var busy = () => QdrantSearchIndexProvider.CallAsync(() => Task.FromException(exhausted), CancellationToken.None);

        (await large.Should().ThrowAsync<PermanentPortException>()).Which.InnerException.Should().BeSameAs(tooLarge);
        await busy.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task A_call_cancelled_by_its_caller__is_a_cancellation()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => QdrantSearchIndexProvider.CallAsync(() => Task.FromException(new RpcException(new Status(StatusCode.Cancelled, "gone"))), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
