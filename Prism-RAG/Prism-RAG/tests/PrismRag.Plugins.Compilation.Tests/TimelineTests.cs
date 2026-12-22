using PrismRag.Abstractions.Documents;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Compilation.Tests;

[Trait("Category", "Unit")]
public sealed class DateNormalizerTests
{
    [Theory]
    [InlineData("2023-05-17", "2023-05-17")]
    [InlineData("17 May 2023", "2023-05-17")]
    [InlineData("the 17th of May 2023", "2023-05-17")]
    [InlineData("May 17, 2023", "2023-05-17")]
    [InlineData("17/05/2023", "2023-05-17")]
    [InlineData("05/17/2023", "2023-05-17")]
    [InlineData("3.4.21", "2021-04-03")]
    [InlineData("Sept. 1 1999", "1999-09-01")]
    public void Full_dates__in_several_formats(string written, string iso)
    {
        var date = DateNormalizer.Normalise(written);

        date!.Iso.Should().Be(iso);
        date.Granularity.Should().Be(DateGranularity.Day);
    }

    [Theory]
    [InlineData("May 2023", "2023-05", DateGranularity.Month)]
    [InlineData("in March of 2020", "2020-03", DateGranularity.Month)]
    [InlineData("2020-03", "2020-03", DateGranularity.Month)]
    [InlineData("2019", "2019", DateGranularity.Year)]
    [InlineData("in 1987", "1987", DateGranularity.Year)]
    public void A_month_and_year__or_a_year_alone(string written, string iso, DateGranularity granularity)
    {
        var date = DateNormalizer.Normalise(written);

        (date!.Iso, date.Granularity).Should().Be((iso, granularity));
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("last year")]
    [InlineData("three weeks ago")]
    [InlineData("next month")]
    [InlineData("soon")]
    [InlineData("")]
    [InlineData("the 32nd of May 2023")]
    [InlineData("the meeting")]
    [InlineData("3 May")]
    public void Relative_expressions_and_what_is_no_date__give_nothing(string written) =>
        DateNormalizer.Normalise(written).Should().BeNull();

    [Theory]
    [InlineData("2019–2021", "2019/2021", "2019-01-01", "2021-12-31")]
    [InlineData("from March 2020 to June 2021", "2020-03/2021-06", "2020-03-01", "2021-06-30")]
    [InlineData("between 2023-05-17 and 2023-06-01", "2023-05-17/2023-06-01", "2023-05-17", "2023-06-01")]
    [InlineData("3 May to 5 June 2021", "2021-05-03/2021-06-05", "2021-05-03", "2021-06-05")]
    [InlineData("the 1990s", "1990/1999", "1990-01-01", "1999-12-31")]
    public void Ranges(string written, string iso, string start, string end)
    {
        var date = DateNormalizer.Normalise(written);

        date!.Iso.Should().Be(iso);
        (date.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), date.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Should().Be((start, end));
    }

    [Fact]
    public void A_range_that_ends_before_it_starts__gives_nothing() =>
        DateNormalizer.Normalise("2021 to 2019").Should().BeNull();

    [Fact]
    public void Dates_sort_across_granularities__by_their_first_day__the_more_precise_first()
    {
        var written = new[] { "June 2021", "2021", "1 June 2021", "2 January 2021", "2020–2022", "May 2021" };

        var ordered = written.Select(text => (Text: text, Date: DateNormalizer.Normalise(text)!)).OrderBy(entry => entry.Date, NormalisedDate.Chronological).Select(entry => entry.Text);

        ordered.Should().Equal("2020–2022", "2021", "2 January 2021", "May 2021", "1 June 2021", "June 2021");
    }
}

[Trait("Category", "Unit")]
public sealed class EntityResolverTests
{
    private static ExtractedEntity Mention(string name, string type = "organisation", string description = "", params string[] sources) => new(name, type, description, sources.Length == 0 ? ["c1"] : sources);

    [Fact]
    public async Task Case_and_punctuation_variants__merge()
    {
        var resolved = await new EntityResolver().ResolveAsync([Mention("Acme Corp.", sources: "c1"), Mention("ACME corp", sources: "c2"), Mention("The Acme Corp", sources: "c3"), Mention("Acme Corp.", sources: "c1")], null, TestContext.Current.CancellationToken);

        var entity = resolved.Should().ContainSingle().Subject;
        entity.Name.Should().Be("Acme Corp.", "it is written so most often");
        entity.Sources.Should().Equal("c1", "c2", "c3");
        entity.Aliases.Should().BeEquivalentTo("Acme Corp.", "ACME corp", "The Acme Corp");
        entity.Key.Should().Be(EntityResolver.KeyOf("Organisation", "acme corp"));
    }

    [Fact]
    public async Task The_same_name_of_another_type__stays_separate()
    {
        var resolved = await new EntityResolver(0.5).ResolveAsync([Mention("Jordan", "person"), Mention("Jordan", "place")], new HashEmbeddingGenerator(), TestContext.Current.CancellationToken);

        resolved.Select(entity => entity.Type).Should().Equal("person", "place");
        resolved.Select(entity => entity.Key).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Names_at_least_as_similar_as_the_threshold__merge()
    {
        var embeddings = new HashEmbeddingGenerator();
        var cosine = ThresholdClusterer.Cosine(embeddings.Embed("Acme Holdings Group"), embeddings.Embed("Acme Holdings"));
        IReadOnlyList<ExtractedEntity> mentions = [Mention("Acme Holdings Group"), Mention("Acme Holdings")];

        var merged = await new EntityResolver(cosine).ResolveAsync(mentions, embeddings, TestContext.Current.CancellationToken);
        var apart = await new EntityResolver(Math.Min(1, cosine + 1e-6)).ResolveAsync(mentions, embeddings, TestContext.Current.CancellationToken);
        var withoutModel = await new EntityResolver(cosine).ResolveAsync(mentions, null, TestContext.Current.CancellationToken);

        merged.Should().ContainSingle();
        apart.Should().HaveCount(2);
        withoutModel.Should().HaveCount(2, "without an embedding model only the same normalised names merge");
    }

    [Fact]
    public async Task Descriptions__are_merged_without_repeats()
    {
        var resolved = await new EntityResolver().ResolveAsync([Mention("Acme", description: "A maker of anvils. Founded in 1920."), Mention("acme", description: "a maker of  anvils.\nIt sells rockets.")], null, TestContext.Current.CancellationToken);

        resolved.Single().Description.Should().Be("A maker of anvils. Founded in 1920. It sells rockets.");
        EntityResolver.Normalise("The  Acme, Inc.").Should().Be("ACME INC");
        EntityResolver.Normalise("The").Should().Be("THE", "a name that is only an article keeps it");
        FluentActions.Invoking(() => new EntityResolver(1.5)).Should().Throw<ArgumentOutOfRangeException>();
        (await new EntityResolver().ResolveAsync([Mention("  ")], null, TestContext.Current.CancellationToken)).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class TimelineCompilerTests
{
    private static async Task<(IReadOnlyList<CompiledArtifact> Events, CompilationOutcome Outcome)> CompileAsync(params string[] texts)
    {
        var chunks = texts.Select((text, index) => Compiling.Chunk(index, text)).ToList();
        var context = Compiling.Context(chunks, new RuleChatClient(), new { batch = 2 });
        var outcome = await new TimelineCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return (context.Written, outcome);
    }

    [Fact]
    public async Task Events__are_sorted_across_mixed_date_formats()
    {
        var (events, _) = await CompileAsync("12 March 2021 | The plant opened.", "2019 | The site was bought.", "05/01/2021 | Building began.", "June 2020 | Permits were granted.");

        events.Select(item => item.Fields["date"]).Should().Equal("2019", "2020-06", "2021-01-05", "2021-03-12");
        events.Select(item => item.Fields["order"]).Should().Equal("000000", "000001", "000002", "000003");
        events[0].Body.Should().Be("The site was bought.");
        events[0].Title.Should().Be("2019: The site was bought.");
        (events[2].Fields["granularity"], events[2].Fields["written"]).Should().Be(("DAY", "05/01/2021"));
    }

    [Fact]
    public async Task Duplicates__are_merged__and_keep_the_sources_of_each()
    {
        var chunks = new[] { "12 March 2021 | The plant opened.", "2021-03-12 | the plant opened", "13 March 2021 | The plant opened." };

        var (events, _) = await CompileAsync(chunks);

        events.Should().HaveCount(2, "the same event on the same day is one; a day later it is another");
        events[0].SourceChunkIds.Should().HaveCount(2);
        events[1].SourceChunkIds.Should().ContainSingle();
    }

    [Fact]
    public async Task An_event_whose_date_does_not_normalise__is_left_out_with_a_warning()
    {
        var (events, outcome) = await CompileAsync("last spring | The roof leaked.", "2022 | The roof was mended.");

        events.Should().ContainSingle().Which.Fields["date"].Should().Be("2022");
        outcome.Warnings.Should().ContainSingle().Which.Code.Should().Be(TimelineCompiler.UndatedWarning);
        (await new TimelineCompiler().CompileAsync(Compiling.Context([], null), TestContext.Current.CancellationToken)).ArtifactsWritten.Should().Be(0);
    }
}

public sealed class TimelineCompilerFixture() : BuiltinCompilerFixture(new TimelineCompiler());

[Trait("Category", "Conformance")]
public sealed class TimelineCompilerConformance(TimelineCompilerFixture fixture) : Conformance.CompilerConformanceTests<TimelineCompilerFixture>(fixture), IClassFixture<TimelineCompilerFixture>;
