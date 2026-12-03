using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>Tag examples that answer from a list, and record what they were asked.</summary>
internal sealed class ListedTagExamples(IReadOnlyList<TaggedExample> examples, Exception? failure = null) : ITagExamples
{
    public List<DatasetId> Asked { get; } = [];

    public Task<IReadOnlyList<TaggedExample>> NearestAsync(DatasetId tagSource, string text, int count, CancellationToken cancellationToken)
    {
        Asked.Add(tagSource);
        return failure is null ? Task.FromResult(examples) : Task.FromException<IReadOnlyList<TaggedExample>>(failure);
    }

    public Task<IReadOnlyList<string>> TagsAsync(DatasetId tagSource, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. examples.SelectMany(example => example.Tags).Distinct()]);
}

/// <summary>The tags of a query (FR-RET-009): the weighted vote of the nearest tagged examples of the tag sets the datasets name.</summary>
[Trait("Category", "Unit")]
public sealed class QueryTagInferenceTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static SearchableDataset Dataset(DatasetId? tagSource = null) =>
        new(DatasetId.New(), WorkspaceId.New(), "Support", "en", RetrievalHarness.Model, RetrievalHarness.Dimensions, 0) { TagSource = tagSource };

    [Fact]
    public async Task The_weights__come_from_the_neighbours__by_their_similarity()
    {
        var source = DatasetId.New();
        var examples = new ListedTagExamples([new("Refunds take five days.", ["billing", "refunds"], 0.9), new("Invoices are monthly.", ["billing"], 0.6), new("Unrelated", ["shipping"], 0)]);

        var weights = await new QueryTagInference(examples).InferAsync([Dataset(source), Dataset(source)], "How do refunds work?", Cancellation);

        examples.Asked.Should().Equal([source], "a tag set named twice is asked once");
        weights.Keys.Should().BeEquivalentTo("billing", "refunds");
        weights["billing"].Should().BeApproximately(1.5 / 2.4, 1e-6);
        weights["refunds"].Should().BeApproximately(0.9 / 2.4, 1e-6);
    }

    [Fact]
    public async Task Without_a_tag_set__the_query_has_no_tags__and_no_example_is_asked_for()
    {
        var examples = new ListedTagExamples([new("Refunds take five days.", ["billing"], 0.9)]);

        var weights = await new QueryTagInference(examples).InferAsync([Dataset()], "How do refunds work?", Cancellation);

        weights.Should().BeEmpty();
        examples.Asked.Should().BeEmpty();
    }

    [Fact]
    public async Task Two_tag_sets__each_vote__and_a_tag_keeps_its_heavier_weight()
    {
        var first = DatasetId.New();
        var second = DatasetId.New();
        var examples = new ListedTagExamples([new("a", ["billing"], 1)]);

        var weights = await new QueryTagInference(examples).InferAsync([Dataset(first), Dataset(second)], "billing", Cancellation);

        examples.Asked.Should().Equal(first, second);
        weights.Should().ContainKey("billing").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void The_vote__is_normalised__keeps_the_heaviest__and_ignores_examples_without_similarity()
    {
        var votes = TagVote.Of([new("a", ["x", "y", "x", " "], 0.5), new("b", ["y", "z"], 0.25), new("c", ["w"], 0)], 2);

        votes.Select(vote => vote.Key).Should().Equal("y", "x");
        votes.Sum(vote => vote.Value).Should().BeApproximately(1, 1e-6);
        TagVote.Of([], 3).Should().BeEmpty();
        TagVote.Of([new("a", ["x"], 1)], 0).Should().BeEmpty();
    }
}

/// <summary>The tag set as the store holds it (FR-DS-010): the tagged chunks of a tag source nearest a text, and its tags by use; and their weight in ranking.</summary>
[Trait("Category", "Unit")]
public sealed class TagExamplesTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<(RetrievalHarness Harness, DatasetId Source)> TagSetAsync()
    {
        var harness = new RetrievalHarness();
        var source = DatasetId.New();
        harness.Catalog.Datasets[source] = new SearchableDataset(source, harness.Workspace, "Tag set", "en", RetrievalHarness.Model, RetrievalHarness.Dimensions, 0);
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { TagSource = source };
        var records = new[]
        {
            Tagged(harness, new Seed("t1", "refund the customer's payment", Dataset: source), "billing", "refunds"),
            Tagged(harness, new Seed("t2", "send the parcel by courier", Dataset: source), "shipping"),
            Tagged(harness, new Seed("t3", "the monthly invoice and payment", Dataset: source), "billing"),
            harness.Record(new Seed("t4", "refund policy without tags", Dataset: source)),
        };
        await harness.Store.GetIndex(CollectionName.Chunks(RetrievalHarness.Dimensions)).UpsertAsync(records, Cancellation);
        return (harness, source);
    }

    private static IndexRecord Tagged(RetrievalHarness harness, Seed seed, params string[] tags)
    {
        var record = harness.Record(seed);
        var fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal) { [IndexFields.Tags] = tags };
        return record with { Fields = fields };
    }

    [Fact]
    public async Task The_nearest_tagged_chunks__come_with_their_tags__and_an_untagged_one_never_does()
    {
        var (harness, source) = await TagSetAsync();
        using (harness)
        {
            await using var scope = harness.Services.CreateAsyncScope();
            var examples = scope.ServiceProvider.GetRequiredService<ITagExamples>();

            var nearest = await examples.NearestAsync(source, "refund the customer's payment", 3, Cancellation);
            var tags = await examples.TagsAsync(source, Cancellation);

            nearest.Should().NotBeEmpty();
            nearest[0].Tags.Should().BeEquivalentTo("billing", "refunds");
            nearest.Should().OnlyContain(example => example.Tags.Count > 0 && example.Similarity >= 0 && example.Similarity <= 1);
            tags.Should().Equal("billing", "refunds", "shipping");
        }
    }

    [Fact]
    public async Task An_unknown_tag_source__an_empty_text__or_no_count__give_nothing()
    {
        var (harness, source) = await TagSetAsync();
        using (harness)
        {
            await using var scope = harness.Services.CreateAsyncScope();
            var examples = scope.ServiceProvider.GetRequiredService<ITagExamples>();

            (await examples.NearestAsync(DatasetId.New(), "refund", 3, Cancellation)).Should().BeEmpty();
            (await examples.NearestAsync(default, "refund", 3, Cancellation)).Should().BeEmpty();
            (await examples.NearestAsync(source, " ", 3, Cancellation)).Should().BeEmpty();
            (await examples.NearestAsync(source, "refund", 0, Cancellation)).Should().BeEmpty();
            (await examples.TagsAsync(DatasetId.New(), Cancellation)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_chunk_whose_tags_match_the_query__ranks_above_an_equal_one_without()
    {
        var (harness, _) = await TagSetAsync();
        using (harness)
        {
            var plain = harness.Record(new Seed("plain", "how a refund is paid back"));
            var tagged = harness.Record(new Seed("tagged", "how a refund is paid back", Ordinal: 1));
            tagged = tagged with { Fields = new Dictionary<string, object?>(tagged.Fields, StringComparer.Ordinal) { [IndexFields.TagFeatures] = new Dictionary<string, double> { ["refunds"] = 1 } } };
            await harness.Store.GetIndex(CollectionName.Chunks(RetrievalHarness.Dimensions)).UpsertAsync([plain, tagged], Cancellation);

            var response = await harness.ResponseAsync("how a refund is paid back");

            response.Chunks[0].Id.Should().Be("tagged");
            response.Chunks[0].FeatureBoost.Should().BeGreaterThan(response.Chunks.Single(chunk => chunk.Id == "plain").FeatureBoost);
        }
    }

    [Fact]
    public async Task A_tag_set_that_cannot_be_read__weighs_nothing__and_the_trace_says_so()
    {
        using var harness = new RetrievalHarness(configure: services => services.AddScoped<ITagExamples>(_ => new ListedTagExamples([], new HttpRequestException("down"))));
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { TagSource = DatasetId.New() };
        await harness.SeedAsync(new Seed("c1", "how a refund is paid back"));

        var response = await harness.ResponseAsync("refund", request => request with { IncludeTrace = true });

        response.Chunks.Should().ContainSingle();
        response.Trace!.Steps.SelectMany(step => step.Notes).Should().Contain(note => note.Contains("tags could not be inferred", StringComparison.Ordinal));
    }

    [Fact]
    public void A_record_s_tags__are_read_in_every_form_a_store_gives_them()
    {
        TagExamples.Tags(new[] { "a", "b" }).Should().Equal("a", "b");
        TagExamples.Tags(System.Text.Json.JsonSerializer.SerializeToElement(new object[] { "a", 1, "b" })).Should().Equal("a", "b");
        TagExamples.Tags(new List<object?> { "a", 2, null }).Should().Equal("a");
        TagExamples.Tags(System.Text.Json.JsonSerializer.SerializeToElement("a")).Should().BeEmpty();
        TagExamples.Tags(null).Should().BeEmpty();
    }

    [Fact]
    public async Task A_tag_source_without_a_collection__or_of_another_workspace__gives_nothing()
    {
        var (harness, source) = await TagSetAsync();
        using (harness)
        {
            var empty = DatasetId.New();
            harness.Catalog.Datasets[empty] = harness.Catalog.Datasets[source] with { Id = empty, EmbeddingDimensions = 8 };
            await using var scope = harness.Services.CreateAsyncScope();
            var examples = scope.ServiceProvider.GetRequiredService<ITagExamples>();

            (await examples.NearestAsync(empty, "refund", 3, Cancellation)).Should().BeEmpty();
            (await examples.TagsAsync(empty, Cancellation)).Should().BeEmpty();
            using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(WorkspaceId.New()))
            {
                (await examples.NearestAsync(source, "refund", 3, Cancellation)).Should().BeEmpty();
            }

            using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(harness.Workspace))
            {
                (await examples.NearestAsync(source, "refund the customer's payment", 3, Cancellation)).Should().NotBeEmpty();
            }
        }
    }
}
