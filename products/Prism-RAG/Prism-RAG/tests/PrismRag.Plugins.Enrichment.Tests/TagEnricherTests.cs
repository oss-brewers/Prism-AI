using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Enrichment.Tests;

/// <summary>A tag set in memory: examples by the word they are near, and its tags.</summary>
internal sealed class TagSet : ITagExamples
{
    public Dictionary<string, TaggedExample[]> Near { get; } = new(StringComparer.Ordinal);

    public List<string> Tags { get; } = [];

    public List<DatasetId> Asked { get; } = [];

    public Task<IReadOnlyList<TaggedExample>> NearestAsync(DatasetId tagSource, string text, int count, CancellationToken cancellationToken)
    {
        Asked.Add(tagSource);
        return Task.FromResult<IReadOnlyList<TaggedExample>>([.. Near.Where(entry => text.Contains(entry.Key, StringComparison.Ordinal)).SelectMany(entry => entry.Value).Take(count)]);
    }

    public Task<IReadOnlyList<string>> TagsAsync(DatasetId tagSource, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(Tags);
}

/// <summary>Scopes that give the tag set as the tag examples.</summary>
internal sealed class Scopes(ITagExamples examples) : IServiceScopeFactory, IServiceScope, IServiceProvider, IAsyncDisposable
{
    public IServiceProvider ServiceProvider => this;

    public IServiceScope CreateScope() => this;

    public object? GetService(Type serviceType) => serviceType == typeof(ITagExamples) ? examples : null;

    public void Dispose()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Auto-tagging from a tag set (FR-ENR-003): the weighted vote of the nearest tagged examples, the model only where there is none.</summary>
[Trait("Category", "Unit")]
public sealed class TagEnricherTests
{
    private static readonly DatasetId _source = new(Guid.Parse("0193a000-0000-7000-8000-000000000001"));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TagEnricher Enricher(TagSet set)
    {
        return new TagEnricher(new Scopes(set));
    }

    private static string Settings(int count = 2, string? source = null) => $$"""{"tagSet":"{{source ?? _source.Value.ToString()}}","count":{{count}}}""";

    private static Dictionary<string, double> Features(Chunk chunk) => chunk.Fields.GetValueOrDefault(IndexFields.TagFeatures).Should().BeAssignableTo<Dictionary<string, double>>().Subject;

    [Fact]
    public async Task The_assigned_tags__are_members_of_the_tag_set__at_most_count__weighted_by_the_neighbours()
    {
        var set = new TagSet();
        set.Near["refund"] = [new("Refunds take five days.", ["billing", "refunds"], 0.9), new("Invoices.", ["billing"], 0.6), new("Couriers.", ["shipping"], 0.1)];
        var chat = new FunctionChatClient(_ => throw new InvalidOperationException("The model is not needed."));
        var chunk = Chunks.Of(1, "How a refund is paid.");

        await Enricher(set).EnrichAsync(new TestEnrichment(Settings(count: 2), chat), [chunk], Cancellation);

        Chunks.Field(chunk, IndexFields.Tags).Should().Equal("billing", "refunds");
        Features(chunk).Should().ContainKeys("billing", "refunds").And.HaveCount(2);
        Features(chunk)["billing"].Should().BeGreaterThan(Features(chunk)["refunds"]);
        chat.Requests.Should().Be(0);
        set.Asked.Should().Equal(_source);
    }

    [Fact]
    public async Task A_chunk_without_neighbours__is_tagged_by_the_model__with_tags_of_the_set_only()
    {
        var set = new TagSet { Tags = { "billing", "shipping", "returns" } };
        var chat = new FunctionChatClient(_ => """{"1": ["shipping", "invented", "returns", "billing"], "2": []}""");
        var first = Chunks.Of(1, "Parcels go out on Mondays.");
        var second = Chunks.Of(2, "Nothing to say.");

        await Enricher(set).EnrichAsync(new TestEnrichment(Settings(count: 2), chat), [first, second], Cancellation);

        Chunks.Field(first, IndexFields.Tags).Should().Equal("shipping", "returns");
        Features(first).Values.Should().AllSatisfy(weight => weight.Should().Be(0.5));
        first.Fields.Should().ContainKey(IndexFields.Tags);
        second.Fields.Should().NotContainKey(IndexFields.Tags);
        chat.Prompts.Single().Should().Contain("- billing").And.Contain("Parcels go out on Mondays.");
    }

    [Fact]
    public async Task The_tags_join_a_person_s__and_keep_the_heavier_weight()
    {
        var set = new TagSet();
        set.Near["refund"] = [new("x", ["billing"], 1)];
        var chunk = Chunks.Of(1, "refund");
        chunk.Fields[IndexFields.Tags] = JsonSerializer.SerializeToElement(new[] { "vip" });
        chunk.Fields[IndexFields.TagFeatures] = JsonSerializer.SerializeToElement(new Dictionary<string, double> { ["vip"] = 1, ["billing"] = 2 });

        await Enricher(set).EnrichAsync(new TestEnrichment(Settings(), null), [chunk], Cancellation);

        Chunks.Field(chunk, IndexFields.Tags).Should().Equal("vip", "billing");
        Features(chunk).Should().BeEquivalentTo(new Dictionary<string, double> { ["vip"] = 1, ["billing"] = 2 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"count":2}""")]
    [InlineData("""{"tagSet":"not a guid"}""")]
    [InlineData("""{"tagSet":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"tagSet":7}""")]
    public async Task Without_a_tag_set__nothing_is_tagged(string? settings)
    {
        var set = new TagSet { Tags = { "billing" } };
        var chunk = Chunks.Of(1, "refund");

        await Enricher(set).EnrichAsync(new TestEnrichment(settings, null), [chunk], Cancellation);

        chunk.Fields.Should().NotContainKey(IndexFields.Tags);
        set.Asked.Should().BeEmpty();
    }

    [Fact]
    public async Task A_tag_set_without_tags__an_empty_chunk__or_no_model__tag_nothing()
    {
        var empty = Chunks.Of(1, "   ");
        var plain = Chunks.Of(2, "Nothing near.");

        await Enricher(new TagSet()).EnrichAsync(new TestEnrichment(Settings(), new FunctionChatClient(_ => "{}")), [empty, plain], Cancellation);
        await Enricher(new TagSet { Tags = { "billing" } }).EnrichAsync(new TestEnrichment(Settings(), null), [plain], Cancellation);

        empty.Fields.Should().NotContainKey(IndexFields.Tags);
        plain.Fields.Should().NotContainKey(IndexFields.Tags);
    }

    [Fact]
    public async Task A_model_that_does_not_answer_json__leaves_the_tags_out__with_a_warning()
    {
        var context = new TestEnrichment(Settings(), new FunctionChatClient(_ => "I would choose billing."));
        var chunk = Chunks.Of(1, "Nothing near.");

        await Enricher(new TagSet { Tags = { "billing" } }).EnrichAsync(context, [chunk], Cancellation);

        chunk.Fields.Should().NotContainKey(IndexFields.Tags);
        context.Warnings.Should().ContainSingle().Which.Code.Should().Be(StructuredCall.MalformedWarning);
    }

    [Fact]
    public void The_descriptor__names_the_fields__and_its_options_require_the_tag_set()
    {
        var descriptor = Enricher(new TagSet()).Descriptor;

        descriptor.Id.Should().Be(TagEnricher.EnricherId);
        descriptor.ProducesFields.Should().Equal(IndexFields.Tags, IndexFields.TagFeatures);
        TagEnricher.TagSet(JsonDocument.Parse(Settings()).RootElement).Should().Be(_source);
    }
}
