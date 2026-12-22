using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// Tag sets (FR-DS-010): a dataset designated a tag source; its tags listed with their counts across it and the datasets
/// that use it; a tag renamed, tags merged and a tag deleted in every chunk that carries them.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class TagSetServiceTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A tag source and a dataset whose auto-tags name it, their chunks tagged as given.
    private async Task<(ChunkSeeds.Seeded Source, ChunkSeeds.Seeded User)> TagSetAsync(Client.PrismRagClient owner)
    {
        var source = await ChunkSeeds.SeedAsync(fixture, "Tag set", "refunds are paid in five days", "the monthly invoice", "parcels ship on Monday");
        var user = await ChunkSeeds.SeedAsync(fixture, "Support", "a refund question", "a question about delivery");
        await TagAsync(source, ["billing", "refunds"], ["billing"], ["shipping"]);
        await TagAsync(user, ["billing"], ["shipping", "delivery"]);
        var designated = await SendAsync<JsonElement>(owner, HttpMethod.Put, $"api/v1/datasets/{source.Dataset}/tag-source", new { enabled = true });
        designated.GetProperty("isTagSource").GetBoolean().Should().BeTrue();
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{user.Dataset}");
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{user.Dataset}", new { enrichment = new { autoTags = new { tagSource = source.Dataset, count = 3 } } }, ifMatch: tagged.Headers.ETag!.Tag);
        return (source, user);
    }

    private Task TagAsync(ChunkSeeds.Seeded seeded, params string[][] tags) =>
        ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var index = services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(64));
            var scope = new IndexScope(WorkspaceId.Parse(fixture.Team), DatasetId.Parse(seeded.Dataset));
            for (var at = 0; at < tags.Length; at++)
            {
                var set = new Dictionary<string, object?>
                {
                    [IndexFields.Tags] = tags[at],
                    [IndexFields.TagFeatures] = tags[at].ToDictionary(tag => tag, _ => 0.5),
                };
                await index.PatchAsync(scope, Filter.Eq(IndexFields.Id, seeded.Chunks[at]), new RecordPatch(set), Cancellation);
            }

            return true;
        });

    private static async Task<Dictionary<string, long>> CountsAsync(Client.PrismRagClient owner, string dataset) =>
        (await SendAsync<List<TagCountDto>>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/tags")).ToDictionary(tag => tag.Tag, tag => tag.Count);

    [Fact]
    public async Task The_tags__are_counted_across_the_tag_source_and_the_datasets_that_use_it()
    {
        using var owner = await fixture.OwnerAsync();
        var (source, _) = await TagSetAsync(owner);

        var counts = await CountsAsync(owner, source.Dataset);

        counts.Should().BeEquivalentTo(new Dictionary<string, long> { ["billing"] = 3, ["shipping"] = 2, ["refunds"] = 1, ["delivery"] = 1 });
    }

    [Fact]
    public async Task A_rename__updates_every_chunk_that_carries_the_tag__in_both_datasets()
    {
        using var owner = await fixture.OwnerAsync();
        var (source, user) = await TagSetAsync(owner);

        var renamed = await SendAsync<TagChangeResponse>(owner, HttpMethod.Post, $"api/v1/datasets/{source.Dataset}/tags:rename", new { from = "billing", to = "payments" });

        renamed.Chunks.Should().Be(3);
        var counts = await CountsAsync(owner, source.Dataset);
        counts.Should().NotContainKey("billing");
        counts["payments"].Should().Be(3);
        var record = await ChunkSeeds.RecordAsync(fixture, user, user.Chunks[0]);
        RankFeatures(record!).Should().ContainKey("payments").And.NotContainKey("billing");
    }

    [Fact]
    public async Task A_merge__sums_the_counts__into_one_tag()
    {
        using var owner = await fixture.OwnerAsync();
        var (source, user) = await TagSetAsync(owner);

        var merged = await SendAsync<TagChangeResponse>(owner, HttpMethod.Post, $"api/v1/datasets/{source.Dataset}/tags:merge", new { tags = new[] { "shipping", "delivery" }, into = "logistics" });

        merged.Chunks.Should().Be(2);
        var counts = await CountsAsync(owner, source.Dataset);
        counts["logistics"].Should().Be(2, "the chunk that had both counts once");
        counts.Should().NotContainKeys("shipping", "delivery");
        var record = await ChunkSeeds.RecordAsync(fixture, user, user.Chunks[1]);
        RankFeatures(record!)["logistics"].Should().Be(1.0, "the weights of the tags merged add up");
    }

    [Fact]
    public async Task A_delete__removes_the_tag_from_every_chunk()
    {
        using var owner = await fixture.OwnerAsync();
        var (source, _) = await TagSetAsync(owner);

        var deleted = await SendAsync<TagChangeResponse>(owner, HttpMethod.Delete, $"api/v1/datasets/{source.Dataset}/tags/refunds");

        deleted.Chunks.Should().Be(1);
        (await CountsAsync(owner, source.Dataset)).Should().NotContainKey("refunds").And.ContainKey("billing");
    }

    [Fact]
    public async Task Invalid_tags__an_unknown_dataset__and_a_reader__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var (source, _) = await TagSetAsync(owner);

        using var blank = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{source.Dataset}/tags:rename", new { from = " ", to = "x" });
        using var none = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{source.Dataset}/tags:merge", new { tags = Array.Empty<string>(), into = "x" });
        using var unknown = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{DatasetId.New()}/tags");
        using var reader = await SendRawAsync(viewer, HttpMethod.Delete, $"api/v1/datasets/{source.Dataset}/tags/billing");

        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        reader.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_tag_source_is_undesignated__and_auto_tags_out_of_range_are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (source, user) = await TagSetAsync(owner);

        var undesignated = await SendAsync<JsonElement>(owner, HttpMethod.Put, $"api/v1/datasets/{source.Dataset}/tag-source", new { enabled = false });
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{user.Dataset}");
        using var tooMany = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{user.Dataset}", new { enrichment = new { autoTags = new { tagSource = source.Dataset, count = 11 } } }, ifMatch: tagged.Headers.ETag!.Tag);

        undesignated.GetProperty("isTagSource").GetBoolean().Should().BeFalse();
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooMany.Content.ReadAsStringAsync(Cancellation)).Should().Contain("enrichment.autoTags");
    }

    private static IReadOnlyDictionary<string, double> RankFeatures(IndexRecord record) => record.Fields.GetValueOrDefault(IndexFields.TagFeatures) switch
    {
        IReadOnlyDictionary<string, double> features => features,
        JsonElement { ValueKind: JsonValueKind.Object } element => element.EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value.GetDouble()),
        _ => new Dictionary<string, double>(),
    };
}
