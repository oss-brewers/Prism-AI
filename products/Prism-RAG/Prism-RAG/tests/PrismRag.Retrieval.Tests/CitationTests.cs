using CsCheck;
using PrismRag.Retrieval.Citations;
using PrismRag.Retrieval.Contracts;
using PrismRag.Testing.Models;

namespace PrismRag.Retrieval.Tests;

internal static class Citing
{
    public static readonly HashSet<int> Supplied = [1, 2, 3, 4, 5];

    public static ParsedAnswer Parse(string answer) => MarkerParser.Parse(answer, Supplied.Contains);

    public static IReadOnlyList<Sentence> Sentences(string text, int minimumTokens = 5) =>
        SentenceSegmenter.Split(text, Analysis.Analyzers.For("en"), minimumTokens);

    public static IReadOnlyList<string> Texts(string text, IReadOnlyList<Sentence> sentences) => [.. sentences.Select(sentence => text[sentence.Start..sentence.End])];
}

[Trait("Category", "Unit")]
public sealed class MarkerParserTests
{
    [Fact]
    public void A_marker_is_removed_with_the_space_before_it__and_its_position_is_where_it_stood()
    {
        var parsed = Citing.Parse("Leave is twenty-five days [ID:1]. Travel is booked [ID:2].");

        parsed.Text.Should().Be("Leave is twenty-five days. Travel is booked.");
        parsed.Markers.Should().BeEquivalentTo([new ParsedMarker(25, [1]), new ParsedMarker(43, [2])], options => options.WithStrictOrdering());
    }

    [Fact]
    public void Several_markers_in_a_bracket__and_markers_side_by_side__are_one_marker_with_every_source()
    {
        Citing.Parse("Leave is long [ID:1, ID:3].").Markers.Single().Sources.Should().Equal(1, 3);
        Citing.Parse("Leave is long [ID:3][ID:1] [ID:1].").Markers.Single().Sources.Should().Equal(1, 3);
        Citing.Parse("Leave is long [id: 2].").Markers.Single().Sources.Should().Equal(2);
    }

    [Fact]
    public void A_marker_of_a_source_not_supplied__is_removed_and_dropped()
    {
        var parsed = Citing.Parse("Leave is long [ID:9]. Pay is monthly [ID:9][ID:2].");

        parsed.Text.Should().Be("Leave is long. Pay is monthly.");
        parsed.Markers.Should().ContainSingle().Which.Sources.Should().Equal(2);
    }

    [Fact]
    public void A_marker_in_code__is_text()
    {
        const string answer = "Use `items[ID:1]` here.\n\n```\nvar x = list[ID:2];\n```\nDone [ID:3].";

        var parsed = Citing.Parse(answer);

        parsed.Text.Should().Contain("`items[ID:1]`").And.Contain("list[ID:2]");
        parsed.Markers.Should().ContainSingle().Which.Sources.Should().Equal(3);
    }

    [Fact]
    public void A_bare_number__is_a_marker_only_where_it_cannot_be_a_list_index__a_footnote_or_a_link()
    {
        Citing.Parse("Leave is long [2].").Markers.Should().ContainSingle().Which.Sources.Should().Equal(2);
        Citing.Parse("[1] The first item\n[2] The second").Markers.Should().BeEmpty("a number that leads its line is an index");
        Citing.Parse("- [1] The first item").Markers.Should().BeEmpty();
        Citing.Parse("See the note [1].\n\n[1]: The note.").Markers.Should().BeEmpty("the answer defines footnote 1");
        Citing.Parse("Read [1](https://example.com).").Markers.Should().BeEmpty("it is a link");
        Citing.Parse("The value [12345] is large.").Text.Should().Contain("[12345]", "more than four digits is no marker");
    }
}

[Trait("Category", "Unit")]
public sealed class SentenceSegmenterTests
{
    [Fact]
    public void Abbreviations__initials_and_decimals_do_not_end_a_sentence()
    {
        const string text = "Dr. Smith pays 3.5 percent, e.g. on bonds. J. Doe agrees with him today!";

        Citing.Texts(text, Citing.Sentences(text, 1)).Should().Equal("Dr. Smith pays 3.5 percent, e.g. on bonds.", "J. Doe agrees with him today!");
    }

    [Fact]
    public void CJK_stops_end_a_sentence_without_a_space()
    {
        const string text = "年假为二十五天。差旅通过前台预订！可以吗？";

        Citing.Texts(text, Citing.Sentences(text, 1)).Should().Equal("年假为二十五天。", "差旅通过前台预订！", "可以吗？");
    }

    [Fact]
    public void Code_blocks_and_tables_are_no_sentences__and_paragraphs_and_list_items_split()
    {
        const string text = "Install the toolkit first\n\n```\nrun install.sh\n```\n| a | b |\n|---|---|\n- Then run it daily\n- And check the logs";

        Citing.Texts(text, Citing.Sentences(text, 1)).Should().Equal("Install the toolkit first", "- Then run it daily", "- And check the logs");
    }

    [Fact]
    public void A_sentence_with_fewer_tokens_than_the_minimum__is_kept_but_not_attributable()
    {
        const string text = "Yes. Annual leave is twenty-five days every year.";

        var sentences = Citing.Sentences(text);

        sentences.Select(sentence => sentence.Attributable).Should().Equal(false, true);
    }
}

[Trait("Category", "Unit")]
public sealed class SimilarityAttributorTests
{
    private static readonly AttributionOptions _options = new();

    private static readonly HashEmbeddingGenerator _embeddings = new(64);

    private static AttributionCandidate Source(int id, string text) =>
        new(id, _embeddings.Embed(text), SimilarityAttributor.TokensOf(text, Analysis.Analyzers.For("en")));

    private static IReadOnlyList<int> Attribute(string sentence, params AttributionCandidate[] sources) =>
        SimilarityAttributor.Attribute(_embeddings.Embed(sentence), SimilarityAttributor.TermsOf(sentence, Analysis.Analyzers.For("en")), sources, _options);

    [Fact]
    public void A_sentence_copied_from_a_source__is_attributed_to_it()
    {
        Attribute("Annual leave is twenty-five days a year.", Source(1, "Annual leave is twenty-five days a year."), Source(2, "The canteen opens at eight."))
            .Should().Equal(1);
    }

    [Fact]
    public void An_unrelated_sentence__gets_no_source_down_to_the_floor()
    {
        Attribute("Quokkas smile happily near sunny beaches.", Source(1, "Annual leave is twenty-five days a year."), Source(2, "The canteen opens at eight."))
            .Should().BeEmpty();
    }

    [Fact]
    public void The_descent_finds_a_weaker_match_on_a_later_round()
    {
        var source = Source(1, "Annual leave is twenty-five days a year, and it may be carried over.");
        var sentence = "Leave carried over is limited by the policy of the company.";
        var similarity = SimilarityAttributor.Similarity(_embeddings.Embed(sentence), SimilarityAttributor.TermsOf(sentence, Analysis.Analyzers.For("en")), source, _options);

        similarity.Should().BeInRange(0.3226, 0.63, "the match is below the first threshold and above the last round's");
        Attribute(sentence, source).Should().Equal(1);
    }

    [Fact]
    public void At_most_four_sources__and_only_those_within_0_99_of_the_best()
    {
        const string text = "Annual leave is twenty-five days a year.";

        Attribute(text, [.. Enumerable.Range(1, 6).Select(id => Source(id, text))]).Should().Equal(1, 2, 3, 4);
        Attribute(text, Source(1, text), Source(2, "Annual leave is twenty-five days in a year for staff.")).Should().Equal(1);
        SimilarityAttributor.Attribute(_embeddings.Embed(text), [], [], _options).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class CitationServiceTests
{
    private static readonly SuppliedSource[] _sources =
    [
        new(1, "Annual leave is twenty-five days a year.") { ChunkId = "c1", DocumentName = "leave.txt", Pages = [2], Score = 0.8 },
        new(2, "Travel is booked through the travel desk.") { ChunkId = "c2", DocumentName = "travel.txt" },
    ];

    private static (CitationService Service, QueryModels Models) Service(int dimensions = 64)
    {
        var models = new QueryModels(dimensions);
        return (new CitationService(models, Analysis.Analyzers, new AttributionOptions()), models);
    }

    [Fact]
    public async Task Stage_A_alone__when_every_sentence_is_cited__with_no_embedding_call()
    {
        var (service, models) = Service();

        var answer = await service.AttributeAsync("Annual leave is twenty-five days a year [ID:1]. Travel is booked through the travel desk [ID:2].", _sources, CitationOptions.Default, TestContext.Current.CancellationToken);

        answer.Text.Should().Be("Annual leave is twenty-five days a year. Travel is booked through the travel desk.");
        answer.Citations.Select(citation => (citation.Start, citation.End, citation.Sources.Single())).Should().Equal((0, 40, 1), (41, 82, 2));
        answer.Sources.Select(source => (source.Id, source.ChunkId, source.DocumentName)).Should().Equal((1, "c1", "leave.txt"), (2, "c2", "travel.txt"));
        answer.Sources[0].Pages.Should().Equal(2);
        models.Resolved.Should().BeEmpty();
    }

    [Fact]
    public async Task Stage_B_fills_an_uncited_sentence__in_one_embedding_call()
    {
        var (service, models) = Service();

        var answer = await service.AttributeAsync("Annual leave is twenty-five days a year [ID:1]. Travel is booked through the travel desk.", _sources, CitationOptions.Default, TestContext.Current.CancellationToken);

        answer.Citations.Select(citation => citation.Sources.Single()).Should().Equal(1, 2);
        models.Resolved.Should().ContainSingle();
    }

    [Fact]
    public async Task Citations_off__return_the_text_with_its_markers_removed__and_no_sources_mean_no_citations()
    {
        var (service, models) = Service();

        var off = await service.AttributeAsync("Leave is long [ID:1].", _sources, CitationOptions.Default with { Enabled = false }, TestContext.Current.CancellationToken);
        var none = await service.AttributeAsync("Leave is long [ID:1]. Annual leave is twenty-five days a year.", [], CitationOptions.Default, TestContext.Current.CancellationToken);
        var markersOnly = await service.AttributeAsync("Annual leave is twenty-five days a year. Travel is booked.", _sources, CitationOptions.Default with { Similarity = false }, TestContext.Current.CancellationToken);

        off.Should().BeEquivalentTo(new CitedAnswer("Leave is long.", [], []));
        none.Citations.Should().BeEmpty();
        none.Text.Should().Be("Leave is long. Annual leave is twenty-five days a year.");
        markersOnly.Citations.Should().BeEmpty();
        models.Resolved.Should().BeEmpty();
    }

    [Fact]
    public async Task A_model_that_cannot_be_reached__leaves_the_citations_of_the_markers__and_a_given_vector_is_not_embedded_again()
    {
        var (service, models) = Service();
        models.Unavailable = true;

        var answer = await service.AttributeAsync("Annual leave is twenty-five days a year [ID:1]. Travel is booked through the travel desk.", _sources, CitationOptions.Default with { EmbeddingModel = "hash@main@scripted" }, TestContext.Current.CancellationToken);

        answer.Citations.Should().ContainSingle().Which.Sources.Should().Equal(1);
        models.Resolved.Should().ContainSingle().Which.Should().NotBeNull();

        models.Unavailable = false;
        using var embeddings = new HashEmbeddingGenerator(64);
        SuppliedSource[] embedded = [.. _sources.Select(source => source with { Vector = embeddings.Embed(source.Text) })];
        var again = await service.AttributeAsync("Travel is booked through the travel desk.", embedded, CitationOptions.Default, TestContext.Current.CancellationToken);
        again.Citations.Should().ContainSingle().Which.Sources.Should().Equal(2);
    }

    [Fact]
    public async Task Two_sources_of_one_number__are_refused()
    {
        var (service, _) = Service();

        await FluentActions.Awaiting(() => service.AttributeAsync("x", [new SuppliedSource(1, "a"), new SuppliedSource(1, "b")], CitationOptions.Default, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<ArgumentException>();
    }
}

[Trait("Category", "Unit")]
public sealed class InlineMarkerRendererTests
{
    [Fact]
    public void Markers_go_at_the_end_of_each_span__before_its_stop()
    {
        var answer = new CitedAnswer("Leave is long. Pay is monthly.", [new CitationSpan(0, 14, [3, 1]), new CitationSpan(15, 30, [2])], []);

        InlineMarkerRenderer.Render(answer).Should().Be("Leave is long [1][3]. Pay is monthly [2].");
    }

    [Fact]
    public void Spans_that_end_together__are_rendered_in_order_of_their_start()
    {
        var answer = new CitedAnswer("Leave is long", [new CitationSpan(0, 13, [2]), new CitationSpan(9, 13, [1])], []);

        InlineMarkerRenderer.Render(answer).Should().Be("Leave is long [2] [1]");
    }

    [Fact]
    public void Rendered_markers_parse_back_to_the_same_text_and_sources()
    {
        var answer = new CitedAnswer("Annual leave is twenty-five days. Travel is booked at the desk!", [new CitationSpan(0, 33, [1, 2]), new CitationSpan(34, 63, [3])], []);

        var parsed = Citing.Parse(InlineMarkerRenderer.Render(answer));

        parsed.Text.Should().Be(answer.Text);
        parsed.Markers.Select(marker => marker.Sources).Should().BeEquivalentTo([new[] { 1, 2 }, new[] { 3 }], options => options.WithStrictOrdering());
    }
}

[Trait("Category", "Unit")]
public sealed class AttributionOptionsTests
{
    [Fact]
    public void The_thresholds_and_the_cap__are_those_of_the_design__and_settings_out_of_range_are_refused()
    {
        var options = new AttributionOptions();

        (options.InitialThreshold, options.Decay, options.Floor, options.BestShare, options.MaximumSources).Should().Be((0.63, 0.8, 0.3, 0.99, 4));
        (options.VectorWeight, options.MinimumTokens).Should().Be((0.9, 5));
        options.Problem().Should().BeNull();
        new AttributionOptions { BestShare = 1.5 }.Problem().Should().Contain("from 0 to 1");
        new AttributionOptions { Decay = 1 }.Problem().Should().Contain("descent ends");
        new AttributionOptions { Floor = 0.7 }.Problem().Should().Contain("descent ends");
        new AttributionOptions { MaximumSources = 0 }.Problem().Should().Contain("at least one");
        new RetrievalOptions { Citations = new AttributionOptions { MinimumTokens = 0 } }.Problem().Should().Contain("at least one");
    }
}

[Trait("Category", "Unit")]
public sealed class CitationProperties
{
    private static readonly string[] _sentences = ["Annual leave is long", "Travel is booked at the desk", "Pay day is monthly", "See `code[ID:2]`", "Dr. Smith agrees", "年假很长", "- an item", "| a | b |"];

    private static readonly string[] _ends = [". ", "! ", "。", "\n\n", " [ID:1]. ", " [ID:9]. ", " [2]. ", " [ID:3, ID:4]. "];

    private static readonly Gen<string> _answers =
        Gen.Select(Gen.Int[0, _sentences.Length - 1], Gen.Int[0, _ends.Length - 1], (sentence, end) => _sentences[sentence] + _ends[end])
            .Array[0, 8]
            .Select(parts => string.Concat(parts));

    [Fact]
    public void Spans_stay_within_the_text_and_never_overlap__and_every_cited_source_was_supplied()
    {
        var service = new CitationService(new QueryModels(64), Analysis.Analyzers, new AttributionOptions());
        SuppliedSource[] sources = [.. Enumerable.Range(1, 4).Select(id => new SuppliedSource(id, $"Annual leave and travel and pay, source {id}."))];

        _answers.Sample(answer =>
        {
            var cited = service.AttributeAsync(answer, sources, CitationOptions.Default, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            cited.Citations.Should().OnlyContain(span => span.Start >= 0 && span.End <= cited.Text.Length && span.Start < span.End && span.Sources.Count > 0);
            cited.Citations.Zip(cited.Citations.Skip(1)).Should().OnlyContain(pair => pair.First.End <= pair.Second.Start);
            cited.Citations.SelectMany(span => span.Sources).Should().OnlyContain(id => id >= 1 && id <= 4);
            cited.Sources.Select(source => source.Id).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        }, iter: 200);
    }
}

[Trait("Category", "Unit")]
public sealed class CitationEdgeTests
{
    private static readonly AttributionOptions _options = new();

    public static TheoryData<string> Abbreviations => [.. SentenceSegmenter.Abbreviations];

    [Theory]
    [MemberData(nameof(Abbreviations))]
    public void A_stop_after_an_abbreviation__ends_no_sentence(string abbreviation)
    {
        var text = $"The rule {abbreviation}. applies to all staff here. It is new.";

        Citing.Sentences(text, 1).Should().HaveCount(2, $"'{abbreviation}.' ends no sentence");
    }

    [Theory]
    [InlineData('"')]
    [InlineData('\'')]
    [InlineData(')')]
    [InlineData('”')]
    [InlineData('’')]
    public void A_stop_before_a_closing_quote_or_bracket__ends_the_sentence(char closing)
    {
        var text = $"He said stop.{closing} Then he left.";

        Citing.Sentences(text, 1).Should().HaveCount(2);
    }

    [Fact]
    public void Paragraphs_with_blank_lines_of_spaces__and_numbered_items__split()
    {
        const string text = "First line here\n  \t\nSecond line here\n1. one item\n2) two items\n10. ten items\nnot a list";

        Citing.Texts(text, Citing.Sentences(text, 1)).Should().Equal("First line here", "Second line here", "1. one item", "2) two items", "10. ten items\nnot a list");
        Citing.Texts("Plain\nline", Citing.Sentences("Plain\nline", 1)).Should().Equal("Plain\nline");
        Citing.Texts("End\n", Citing.Sentences("End\n", 1)).Should().Equal("End");
    }

    [Fact]
    public void A_sentence_of_exactly_the_minimum_of_tokens__is_attributable()
    {
        Citing.Sentences("Annual leave lasts twenty days.").Single().Attributable.Should().BeTrue("it has five tokens");
        Citing.Sentences("Annual leave lasts twenty.").Single().Attributable.Should().BeFalse();
    }

    [Fact]
    public void Markers_at_the_start_of_a_line__at_the_end__after_a_line_break__and_inline_code_inside_a_block()
    {
        Citing.Parse("[ID:1] Leave is long.").Markers.Single().Position.Should().Be(0, "an ID marker is one wherever it stands");
        Citing.Parse("Leave is long [2]").Markers.Single().Sources.Should().Equal(2);
        Citing.Parse("Leave is long\n[2] more").Markers.Should().BeEmpty("a bare number that leads its line is an index");
        Citing.Parse("Leave is long\n[ID:2] more").Text.Should().Be("Leave is long\n more", "the line break before a marker stays");
        Citing.Parse("Leave is long.\nPay is [3] monthly.").Markers.Single().Sources.Should().Equal(3);
        Citing.Parse("```\nuse `x[ID:1]` here\n```\nDone [ID:2].").Markers.Single().Sources.Should().Equal(2);
    }

    [Fact]
    public async Task A_marker_at_the_start_of_the_answer_or_of_a_sentence__cites_the_sentence_before__or_the_first()
    {
        var service = new CitationService(new QueryModels(64), Analysis.Analyzers, new AttributionOptions());
        SuppliedSource[] sources = [new(1, "a"), new(2, "b")];
        var off = CitationOptions.Default with { Similarity = false };

        var first = await service.AttributeAsync("[ID:1] Leave is long.", sources, off, TestContext.Current.CancellationToken);
        var between = await service.AttributeAsync("Leave is long.\n[ID:2]Pay is monthly.", sources, off, TestContext.Current.CancellationToken);
        var empty = await service.AttributeAsync("[ID:1]", sources, off, TestContext.Current.CancellationToken);

        first.Citations.Single().Should().BeEquivalentTo(new CitationSpan(1, 15, [1]));
        between.Citations.Single().Should().BeEquivalentTo(new CitationSpan(0, 14, [2]));
        empty.Citations.Should().BeEmpty();
        empty.Text.Should().BeEmpty();
    }

    [Fact]
    public void The_similarity_is_0_9_of_the_cosine_and_0_1_of_the_keyword_share__and_tokens_are_counted()
    {
        using var embeddings = new HashEmbeddingGenerator(64);
        var analyzer = Analysis.Analyzers.For("en");
        var source = new AttributionCandidate(1, new float[] { 1, 0 }, SimilarityAttributor.TokensOf("leave leave policy", analyzer));
        var terms = SimilarityAttributor.TermsOf("leave rules", analyzer);

        SimilarityAttributor.Similarity(new float[] { 1, 0 }, terms, source, _options).Should().BeApproximately((0.9 * 1) + (0.1 * 0.5), 1e-9);
        SimilarityAttributor.Similarity(new float[] { 0, 1 }, terms, source, _options).Should().BeApproximately(0.1 * 0.5, 1e-9);
        var leave = analyzer.Analyze("leave", PrismRag.Abstractions.Documents.AnalysisMode.Index)[0].Text;
        source.Tokens.Counts[leave].Should().Be(2);
        terms.Should().HaveCount(2);
    }

    [Fact]
    public void The_best_sources_are_the_ones_kept_under_the_cap__and_a_share_of_1_keeps_every_equal_best()
    {
        var analyzer = Analysis.Analyzers.For("en");
        var near = new AttributionCandidate(1, new float[] { 1, 0.1f }, SimilarityAttributor.TokensOf("x", analyzer));
        var far = new AttributionCandidate(2, new float[] { 1, 0.6f }, SimilarityAttributor.TokensOf("x", analyzer));
        var same = new AttributionCandidate(3, new float[] { 1, 0.1f }, SimilarityAttributor.TokensOf("x", analyzer));

        SimilarityAttributor.Attribute(new float[] { 1, 0 }, [], [far, near], new AttributionOptions { BestShare = 0, MaximumSources = 1 }).Should().Equal(1);
        SimilarityAttributor.Attribute(new float[] { 1, 0 }, [], [near, same, far], new AttributionOptions { BestShare = 1 }).Should().Equal(1, 3);
    }

    [Fact]
    public void A_span_of_stops_alone__gets_its_markers_before_its_own_stops_only()
    {
        InlineMarkerRenderer.Render(new CitedAnswer("..", [new CitationSpan(1, 2, [1])], [])).Should().Be(". [1].");
    }

    [Fact]
    public async Task Every_entry_point__refuses_a_missing_argument__and_two_sources_of_one_number_are_named()
    {
        var analyzer = Analysis.Analyzers.For("en");
        var service = new CitationService(new QueryModels(64), Analysis.Analyzers, _options);
        var candidate = new AttributionCandidate(1, new float[] { 1 }, SimilarityAttributor.TokensOf("x", analyzer));

        FluentActions.Invoking(() => new CitationRegistry(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new CitationRegistry([null!])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new CitationRegistry([new SuppliedSource(7, "a"), new SuppliedSource(7, "b")])).Should().Throw<ArgumentException>().WithMessage("*7*");
        FluentActions.Invoking(() => TextRegions.Skipped(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => TextRegions.At(null!, 0)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => MarkerParser.Parse(null!, _ => true)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => MarkerParser.Parse("x", null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SentenceSegmenter.Split(null!, analyzer, 1)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SentenceSegmenter.Split("x", null!, 1)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.Similarity(new float[] { 1 }, [], null!, _options)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.Similarity(new float[] { 1 }, [], candidate, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.Attribute(new float[] { 1 }, null!, [], _options)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.Attribute(new float[] { 1 }, [], null!, _options)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.Attribute(new float[] { 1 }, [], [], null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.TokensOf("x", null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SimilarityAttributor.TermsOf("x", null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InlineMarkerRenderer.Render(null!)).Should().Throw<ArgumentNullException>();
        var ct = TestContext.Current.CancellationToken;
        await FluentActions.Awaiting(() => service.AttributeAsync(null!, [], CitationOptions.Default, ct)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => service.AttributeAsync("x", null!, CitationOptions.Default, ct)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => service.AttributeAsync("x", [], null!, ct)).Should().ThrowAsync<ArgumentNullException>();
        service.RenderInline(new CitedAnswer("Leave.", [new CitationSpan(0, 6, [1])], [])).Should().Be("Leave [1].");
    }
}
