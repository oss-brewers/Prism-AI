using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>The edges of tag sets and of the rows' typing: unknown datasets, a person's tags changed with the set, and each form a store gives fields in.</summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class TagSetEdgeTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unknown_dataset__is_not_found_by_every_operation_on_tags()
    {
        var unknown = DatasetId.New();

        var codes = await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var tags = services.GetRequiredService<TagSetService>();
            return new[]
            {
                (await tags.DesignateAsync(unknown, true, Cancellation)).Error.Code,
                (await tags.ListAsync(unknown, Cancellation)).Error.Code,
                (await tags.RenameAsync(unknown, new RenameTagRequest("a", "b"), Cancellation)).Error.Code,
                (await tags.MergeAsync(unknown, new MergeTagsRequest(["a"], "b"), Cancellation)).Error.Code,
                (await tags.DeleteAsync(unknown, "a", Cancellation)).Error.Code,
            };
        });

        codes.Should().OnlyContain(code => code == KnowledgeErrors.DatasetNotFound);
    }

    [Fact]
    public async Task A_person_s_tags_of_a_chunk__change_with_a_rename__so_that_a_document_parsed_again_keeps_it()
    {
        using var owner = await fixture.OwnerAsync();
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Tagged by hand", "a chunk a person tagged");
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { tags = new[] { "hr", "leave" } });

        var renamed = await SendAsync<TagChangeResponse>(owner, HttpMethod.Post, $"api/v1/datasets/{seeded.Dataset}/tags:rename", new { from = "hr", to = "people" });
        var kept = await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var dataset = DatasetId.Parse(seeded.Dataset);
            var overrides = await services.GetRequiredService<Infrastructure.KnowledgeDbContext>().ChunkOverrides.AsNoTracking().Where(entry => entry.DatasetId == dataset).ToListAsync(Cancellation);
            return overrides.Single().Patch.Tags;
        });

        renamed.Chunks.Should().Be(1);
        kept.Should().Equal("people", "leave");
        var record = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);
        TagSetService.Tags(record!.Fields.GetValueOrDefault(IndexFields.Tags)).Should().Equal("people", "leave");
    }

    [Fact]
    public void The_tags_and_their_weights__are_read_in_every_form_a_store_gives_them()
    {
        TagSetService.Tags(new[] { "a" }).Should().Equal("a");
        TagSetService.Tags(JsonSerializer.SerializeToElement(new object[] { "a", 2 })).Should().Equal("a");
        TagSetService.Tags(new List<object?> { "a", 3, null }).Should().Equal("a");
        TagSetService.Tags(7).Should().BeEmpty();

        TagSetService.Features(new Dictionary<string, double> { ["a"] = 0.5 }).Should().Equal(new Dictionary<string, double> { ["a"] = 0.5 });
        TagSetService.Features(new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2L, ["c"] = 0.25, ["d"] = JsonSerializer.SerializeToElement(0.75), ["e"] = "x" })
            .Should().Equal(new Dictionary<string, double> { ["a"] = 1, ["b"] = 2, ["c"] = 0.25, ["d"] = 0.75 });
        TagSetService.Features(JsonSerializer.SerializeToElement(new { a = 0.5, b = "x" })).Should().Equal(new Dictionary<string, double> { ["a"] = 0.5 });
        TagSetService.Features(null).Should().BeEmpty();
    }

    [Fact]
    public void A_column__is_typed_by_its_values()
    {
        static IReadOnlyList<JsonElement> Values(params object?[] values) => [.. values.Select(value => JsonSerializer.SerializeToElement(value))];

        DatasetRowQueries.TypeOf(Values()).Should().Be("text");
        DatasetRowQueries.TypeOf(Values(null, null)).Should().Be("text");
        DatasetRowQueries.TypeOf(Values(1, 2.5, null)).Should().Be("numeric");
        DatasetRowQueries.TypeOf(Values(true, false)).Should().Be("boolean");
        DatasetRowQueries.TypeOf(Values("2025-01-14", "2025-03-02T10:00:00Z")).Should().Be("timestamptz");
        DatasetRowQueries.TypeOf(Values("2025-01-14", "soon")).Should().Be("text");
        DatasetRowQueries.TypeOf(Values("2025-99-99")).Should().Be("text");
        DatasetRowQueries.TypeOf(Values(1, "one")).Should().Be("text");
        DatasetRowQueries.Relation([new RowColumn("It's \"odd\"", "text", [])]).Should().Contain("r.fields->>'It''s \"odd\"'").And.Contain("AS \"It's \"\"odd\"\"\"");
    }

    [Fact]
    public async Task A_tag_that_is_missing__blank_or_too_long__is_refused_before_anything_is_read()
    {
        var dataset = DatasetId.New();
        var tooLong = new string('t', TagSetService.MaximumTagLength + 1);

        var errors = await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var tags = services.GetRequiredService<TagSetService>();
            return new[]
            {
                (await tags.RenameAsync(dataset, new RenameTagRequest(null!, "b"), Cancellation)).Error,
                (await tags.RenameAsync(dataset, new RenameTagRequest("a", null!), Cancellation)).Error,
                (await tags.RenameAsync(dataset, new RenameTagRequest("a", tooLong), Cancellation)).Error,
                (await tags.MergeAsync(dataset, new MergeTagsRequest(null!, "b"), Cancellation)).Error,
                (await tags.MergeAsync(dataset, new MergeTagsRequest([null!], "b"), Cancellation)).Error,
                (await tags.MergeAsync(dataset, new MergeTagsRequest(["a"], null!), Cancellation)).Error,
                (await tags.DeleteAsync(dataset, null!, Cancellation)).Error,
                (await tags.DeleteAsync(dataset, tooLong, Cancellation)).Error,
            };
        });

        errors.Should().OnlyContain(error => error.Code == KnowledgeErrors.DatasetInvalid);
    }

    [Fact]
    public void Tags_replaced_by_one__give_it_the_sum_of_their_weights__in_the_place_of_the_first()
    {
        KeyValuePair<string, double?> Tag(string name, double? weight) => new(name, weight);
        string Shown(IReadOnlyList<KeyValuePair<string, double?>> tags) => string.Join(",", tags.Select(tag => FormattableString.Invariant($"{tag.Key}={tag.Value}")));

        Shown(TagSetService.Replace([Tag("x", 1), Tag("a", 0.25), Tag("b", null), Tag("c", 0.5)], ["a", "c"], "m")).Should().Be("x=1,m=0.75,b=");
        Shown(TagSetService.Replace([Tag("a", null), Tag("m", 0.5)], ["a"], "m")).Should().Be("m=0.5");
        Shown(TagSetService.Replace([Tag("a", null)], ["a"], "m")).Should().Be("m=");
        Shown(TagSetService.Replace([Tag("x", 1)], ["a"], "m")).Should().Be("x=1");
    }
}
