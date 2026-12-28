using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Search;

public sealed class IndexScopeTests
{
    private static readonly TenantId _workspace = TenantId.New();
    private static readonly DatasetId _first = DatasetId.New();
    private static readonly DatasetId _second = DatasetId.New();

    [Fact]
    public void Type__has_no_constructor_without_a_workspace()
    {
        var constructors = typeof(IndexScope).GetConstructors();

        constructors.Should().NotBeEmpty();
        constructors.Should().OnlyContain(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(TenantId)));
    }

    [Fact]
    public void Constructor__an_empty_workspace__is_refused()
    {
        var act = () => new IndexScope(default, _first);

        act.Should().Throw<ArgumentException>().WithParameterName("workspace");
    }

    [Fact]
    public void Constructor__no_datasets__is_refused()
    {
        var none = () => new IndexScope(_workspace);
        var emptyList = () => new IndexScope(_workspace, (IReadOnlyList<DatasetId>)[]);

        none.Should().Throw<ArgumentException>().WithParameterName("datasets");
        emptyList.Should().Throw<ArgumentException>().WithParameterName("datasets");
    }

    [Fact]
    public void Constructor__an_empty_dataset_id__is_refused()
    {
        var act = () => new IndexScope(_workspace, _first, default);

        act.Should().Throw<ArgumentException>().WithParameterName("datasets");
    }

    [Fact]
    public void Equals__the_same_workspace_and_set_of_datasets__is_equal_whatever_the_order_or_repetition()
    {
        var scope = new IndexScope(_workspace, _first, _second);
        var reordered = new IndexScope(_workspace, _second, _first, _second);

        reordered.Should().Be(scope);
        reordered.GetHashCode().Should().Be(scope.GetHashCode());
        reordered.Datasets.Should().HaveCount(2);
    }

    [Fact]
    public void Equals__another_workspace_or_another_dataset__is_not_equal()
    {
        var scope = new IndexScope(_workspace, _first);

        scope.Should().NotBe(new IndexScope(TenantId.New(), _first));
        scope.Should().NotBe(new IndexScope(_workspace, _second));
        scope.Should().NotBe(new IndexScope(_workspace, _first, _second));
    }
}

public sealed class SearchRequestTests
{
    private static readonly IndexScope _scope = new(TenantId.New(), DatasetId.New());
    private static readonly LexicalQuery _lexical = new() { Terms = [new WeightedTerm("report")] };

    [Fact]
    public void Defaults__fusion_is_a_weighted_sum_of_seven_tenths_lexical_and_three_tenths_dense()
    {
        var request = new SearchRequest(_scope);

        request.Fusion.Strategy.Should().Be(FusionSpec.WeightedSumStrategy);
        request.Fusion.LexicalWeight.Should().Be(0.7);
        request.Fusion.DenseWeight.Should().Be(0.3);
    }

    [Fact]
    public void Defaults__limit_is_64_and_unavailable_records_are_left_out()
    {
        var request = new SearchRequest(_scope);

        request.Limit.Should().Be(64);
        request.Offset.Should().Be(0);
        request.IncludeUnavailable.Should().BeFalse();
        request.Fields.Should().Be(FieldSelection.Default);
    }

    [Fact]
    public void Constructor__a_missing_scope__is_refused()
    {
        var act = () => new SearchRequest(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Validate__no_query_leg__is_invalid()
    {
        var request = new SearchRequest(_scope);

        var outcome = request.Validate();

        request.HasQuery.Should().BeFalse();
        outcome.IsValid.Should().BeFalse();
        outcome.Issues.Should().ContainSingle().Which.Message.Should().Contain("at least one");
    }

    [Fact]
    public void Validate__any_one_query_leg__is_valid()
    {
        var vector = new float[] { 0.1f, 0.2f };
        SearchRequest[] requests =
        [
            new(_scope) { Lexical = _lexical },
            new(_scope) { Lexical = new LexicalQuery { RawText = "annual report" } },
            new(_scope) { Lexical = new LexicalQuery { Phrases = [new PhraseTerm(["annual", "report"], Slop: 1)] } },
            new(_scope) { Dense = new DenseQuery(vector) },
            new(_scope) { Sparse = new SparseQuery(new SparseVector(new[] { 1, 5 }, new[] { 0.5f, 0.25f })) },
            new(_scope) { Regex = new RegexQuery("INV-\\d+") },
        ];

        foreach (var request in requests)
        {
            request.HasQuery.Should().BeTrue();
            request.Validate().IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public void Validate__paging_out_of_range__names_the_field()
    {
        var negativeOffset = new SearchRequest(_scope) { Lexical = _lexical, Offset = -1 }.Validate();
        var noLimit = new SearchRequest(_scope) { Lexical = _lexical, Limit = 0 }.Validate();
        var hugeLimit = new SearchRequest(_scope) { Lexical = _lexical, Limit = SearchRequest.MaximumLimit + 1 }.Validate();

        negativeOffset.Issues.Should().ContainSingle().Which.Field.Should().Be("Offset");
        noLimit.Issues.Should().ContainSingle().Which.Field.Should().Be("Limit");
        hugeLimit.Issues.Should().ContainSingle().Which.Field.Should().Be("Limit");
    }

    [Fact]
    public void Validate__an_empty_query_leg__names_the_leg()
    {
        var emptyVector = new SearchRequest(_scope) { Dense = new DenseQuery(ReadOnlyMemory<float>.Empty) }.Validate();
        var noNeighbours = new SearchRequest(_scope) { Dense = new DenseQuery(new float[] { 1f }, K: 0) }.Validate();
        var emptyLexical = new SearchRequest(_scope) { Lexical = new LexicalQuery() }.Validate();
        var noMatches = new SearchRequest(_scope) { Lexical = _lexical with { K = 0 } }.Validate();
        var emptyPattern = new SearchRequest(_scope) { Regex = new RegexQuery(string.Empty) }.Validate();

        emptyVector.Issues.Should().ContainSingle().Which.Field.Should().Be("Dense");
        noNeighbours.Issues.Should().ContainSingle().Which.Field.Should().Be("Dense");
        emptyLexical.Issues.Should().ContainSingle().Which.Field.Should().Be("Lexical");
        noMatches.Issues.Should().ContainSingle().Which.Field.Should().Be("Lexical");
        emptyPattern.Issues.Should().ContainSingle().Which.Field.Should().Be("Regex");
    }
}

public sealed class FusionSpecTests
{
    [Fact]
    public void WeightedSum__keeps_the_weights()
    {
        var spec = FusionSpec.WeightedSum(lexical: 0.4, dense: 0.6);

        spec.Strategy.Should().Be("weighted-sum");
        spec.LexicalWeight.Should().Be(0.4);
        spec.DenseWeight.Should().Be(0.6);
    }

    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(0.0, 1.0)]
    public void WeightedSum__one_weight_of_zero__is_allowed(double lexical, double dense)
    {
        var spec = FusionSpec.WeightedSum(lexical, dense);

        (spec.LexicalWeight + spec.DenseWeight).Should().Be(1.0);
    }

    [Theory]
    [InlineData(-0.1, 1.0)]
    [InlineData(1.0, -0.1)]
    [InlineData(0.0, 0.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(1.0, double.PositiveInfinity)]
    public void WeightedSum__a_negative_weight_or_two_zeros__is_refused(double lexical, double dense)
    {
        var act = () => FusionSpec.WeightedSum(lexical, dense);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ReciprocalRank__uses_a_rank_constant_of_60_unless_told_otherwise()
    {
        FusionSpec.ReciprocalRank().RankConstant.Should().Be(60);
        FusionSpec.ReciprocalRank(20).RankConstant.Should().Be(20);
        FusionSpec.ReciprocalRank().Strategy.Should().Be("rrf");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ReciprocalRank__a_rank_constant_that_is_not_positive__is_refused(int k)
    {
        var act = () => FusionSpec.ReciprocalRank(k);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Custom__names_a_plugin_strategy_and_applies_the_same_rules()
    {
        var spec = FusionSpec.Custom("learned", lexical: 2, dense: 1, k: 10);
        var noName = () => FusionSpec.Custom(" ");
        var twoZeros = () => FusionSpec.Custom("learned", 0, 0);
        var noRank = () => FusionSpec.Custom("learned", k: 0);

        spec.Strategy.Should().Be("learned");
        spec.Should().Be(FusionSpec.Custom("learned", 2, 1, 10));
        noName.Should().Throw<ArgumentException>();
        twoZeros.Should().Throw<ArgumentOutOfRangeException>();
        noRank.Should().Throw<ArgumentOutOfRangeException>();
    }
}

public sealed class SearchSchemaTests
{
    [Fact]
    public void CollectionName__is_named_after_what_it_holds_and_the_width_of_its_vectors()
    {
        CollectionName.Chunks(1024).Value.Should().Be("chunks_d1024");
        CollectionName.Memory(384).ToString().Should().Be("memory_d384");
        CollectionName.Chunks(1024).Should().Be(new CollectionName("chunks_d1024"));
        default(CollectionName).IsEmpty.Should().BeTrue();
        default(CollectionName).ToString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Chunks")]
    [InlineData("1chunks")]
    [InlineData("chunks-d1024")]
    [InlineData("chunks d1024")]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234")]
    public void CollectionName__a_name_that_is_not_a_short_lower_case_identifier__is_refused(string name)
    {
        var act = () => new CollectionName(name);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-8)]
    public void CollectionName__dimensions_that_are_not_positive__are_refused(int dimensions)
    {
        var act = () => CollectionName.Chunks(dimensions);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void FieldSpec__each_factory_sets_the_portable_type_and_only_what_belongs_to_it()
    {
        FieldSpec.Keyword("tags", isArray: true).Should().Match<FieldSpec>(field => field.Type == FieldType.Keyword && field.IsArray);
        FieldSpec.Text("text", "en").Should().Match<FieldSpec>(field => field.Type == FieldType.Text && field.Language == "en" && !field.IsArray);
        FieldSpec.Integer("pages", isArray: true).Should().Match<FieldSpec>(field => field.Type == FieldType.Integer && field.IsArray);
        FieldSpec.Float("priority").Type.Should().Be(FieldType.Float);
        FieldSpec.Boolean("available").Type.Should().Be(FieldType.Boolean);
        FieldSpec.DateTime("updated_at").Type.Should().Be(FieldType.DateTime);
        FieldSpec.SparseVector("sparse").Type.Should().Be(FieldType.SparseVector);
        FieldSpec.Json("metadata").Type.Should().Be(FieldType.Json);
        FieldSpec.DenseVector("vector", 1024).Should().Match<FieldSpec>(field =>
            field.Type == FieldType.DenseVector && field.Dimensions == 1024 && field.Metric == VectorMetric.Cosine);
        FieldSpec.Keyword("kind").Dimensions.Should().BeNull();
    }

    [Fact]
    public void FieldSpec__a_field_without_a_name_or_a_vector_without_dimensions__is_refused()
    {
        var noName = () => FieldSpec.Keyword(" ");
        var noDimensions = () => FieldSpec.DenseVector("vector", 0);

        noName.Should().Throw<ArgumentException>();
        noDimensions.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void CollectionSpec__finds_a_field_by_name()
    {
        var spec = new CollectionSpec(CollectionName.Chunks(8), [FieldSpec.Keyword(IndexFields.Id), FieldSpec.Text(IndexFields.Text)]);

        spec.FindField(IndexFields.Text).Should().NotBeNull();
        spec.FindField("missing").Should().BeNull();
        spec.Fields.Should().HaveCount(2);
    }

    [Fact]
    public void CollectionSpec__no_name_no_fields_or_a_repeated_field__is_refused()
    {
        var noName = () => new CollectionSpec(default, [FieldSpec.Keyword("id")]);
        var noFields = () => new CollectionSpec(CollectionName.Chunks(8), []);
        var repeated = () => new CollectionSpec(CollectionName.Chunks(8), [FieldSpec.Keyword("id"), FieldSpec.Text("id")]);

        noName.Should().Throw<ArgumentException>();
        noFields.Should().Throw<ArgumentException>();
        repeated.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void RecordPatch__sets_and_removes_fields()
    {
        var patch = new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = false }, [IndexFields.Summary]);
        var removeOnly = new RecordPatch(remove: [IndexFields.Tags]);

        patch.Set.Should().ContainKey(IndexFields.Available);
        patch.Remove.Should().Equal(IndexFields.Summary);
        removeOnly.Set.Should().BeEmpty();
    }

    [Fact]
    public void RecordPatch__a_patch_that_changes_nothing_or_contradicts_itself__is_refused()
    {
        var nothing = () => new RecordPatch();
        var contradiction = () => new RecordPatch(new Dictionary<string, object?> { ["tags"] = "a" }, ["tags"]);

        nothing.Should().Throw<ArgumentException>();
        contradiction.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void FieldSelection__the_default_is_every_field_without_vectors()
    {
        FieldSelection.Default.IsEverything.Should().BeTrue();
        FieldSelection.Default.IncludeVectors.Should().BeFalse();
        FieldSelection.All.IncludeVectors.Should().BeTrue();
        FieldSelection.Default.WithVectors().Should().Be(FieldSelection.All);
    }

    [Fact]
    public void FieldSelection__only_names_fields_once_and_compares_by_content()
    {
        var selection = FieldSelection.Only("text", "title", "text");
        var none = () => FieldSelection.Only();

        selection.Fields.Should().Equal("text", "title");
        selection.IsEverything.Should().BeFalse();
        selection.Should().Be(FieldSelection.Only("text", "title"));
        selection.GetHashCode().Should().Be(FieldSelection.Only("text", "title").GetHashCode());
        selection.Should().NotBe(selection.WithVectors());
        none.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SparseVector__needs_one_weight_for_every_index()
    {
        var vector = new SparseVector(new[] { 3, 9 }, new[] { 0.5f, 1.5f });
        var uneven = () => new SparseVector(new[] { 3, 9 }, new[] { 0.5f });

        vector.Count.Should().Be(2);
        uneven.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SearchCapabilities__each_capability_is_its_own_bit()
    {
        var values = Enum.GetValues<SearchCapabilities>().Where(value => value != SearchCapabilities.None).ToArray();

        values.Should().HaveCount(14, "C7.2 added AddFields");
        values.Select(value => (int)value).Should().OnlyContain(value => int.IsPow2(value));
        (SearchCapabilities.Lexical | SearchCapabilities.Dense).HasFlag(SearchCapabilities.Dense).Should().BeTrue();
    }
}

public sealed class ChunkCollectionTests
{
    [Fact]
    public void The_chunk_collection__has_the_fields_of_the_record_schema_and_a_vector_of_its_dimensions()
    {
        var spec = ChunkCollection.Spec(1024);

        spec.Name.Should().Be(CollectionName.Chunks(1024));
        spec.FindField(IndexFields.Vector)!.Dimensions.Should().Be(1024);
        spec.FindField(IndexFields.Text)!.Type.Should().Be(FieldType.Text);
        spec.FindField(IndexFields.Questions)!.IsArray.Should().BeTrue();
        spec.FindField(IndexFields.Metadata)!.Type.Should().Be(FieldType.Json);
        spec.Fields.Select(field => field.Name).Should().NotContain([IndexFields.Id, IndexFields.TenantId, IndexFields.DatasetId, IndexFields.DocumentId, IndexFields.Generation]);
        spec.FindField(IndexFields.AclDocuments).Should().Be(FieldSpec.Keyword(IndexFields.AclDocuments, isArray: true), "C7.2: L03, section 2.1");
        spec.Fields.Should().NotContain(field => field.Type == FieldType.SparseVector, "no collection declares a sparse vector (C7.2)");
    }

    [Theory]
    [InlineData("chunks_d1024", true)]
    [InlineData("next_chunks_d4", true)]
    [InlineData("", false)]
    [InlineData("Chunks_d4", false)]
    [InlineData("chunks-d4", false)]
    [InlineData("9chunks", false)]
    public void A_collection_name_given_back_by_a_store__is_read_without_throwing(string value, bool valid)
    {
        CollectionName.TryCreate(value, out var name).Should().Be(valid);
        name.Value.Should().Be(valid ? value : null);
    }
}
