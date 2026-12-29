using System.Net;
using System.Text.Json;

namespace PrismRag.Retrieval.Tests.Answers;

/// <summary>Attributing a caller's text to passages by handle (C5.2, <c>CitationAttributeTests</c>; L08, section 9).</summary>
[Trait("Category", "Component")]
[Collection(RetrievalDatabaseCollection.Name)]
public sealed class CitationAttributeTests(RetrievalApiHost fixture) : IClassFixture<RetrievalApiHost>
{
    private async Task<string> RefAsync()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "How long is annual leave?", datasets = new[] { fixture.Dataset }, settings = new { similarityThreshold = 0.0 } });
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return body.GetProperty("chunks").EnumerateArray().First(chunk => chunk.GetProperty("id").GetString() == "leave").GetProperty("ref").GetString()!;
    }

    [Fact]
    public async Task A_text_citing_a_passage_by_its_handle__is_attributed_to_it()
    {
        var handle = await RefAsync();
        using var owner = await fixture.OwnerAsync(fixture.Team);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/citations:attribute", new
        {
            text = "Annual leave is twenty-five days [ID:1].",
            sources = new[] { new { id = 1, @ref = handle } },
            attribute = false,
        });

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days.");
        body.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
        var source = body.GetProperty("sources")[0];
        (source.GetProperty("kind").GetString(), source.GetProperty("chunkId").GetString()).Should().Be(("corpus", "leave"));
    }

    [Fact]
    public async Task Supplied_text__is_attributed__and_marked_supplied_without_a_document()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/citations:attribute", new
        {
            text = "The office opens at nine [ID:1].",
            sources = new[] { new { id = 1, text = "The office opens at nine every weekday." } },
            attribute = false,
        });

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        var source = body.GetProperty("sources")[0];
        source.GetProperty("kind").GetString().Should().Be("supplied");
        source.GetProperty("document").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_forged_handle__and_one_of_another_tenant__are_refused()
    {
        var handle = await RefAsync();
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var stranger = fixture.Host.Identities.Register($"stranger-{Guid.CreateVersion7():N}@example.com");
        using var other = fixture.Connect(stranger.Email);
        other.Workspace = stranger.PersonalTenant;

        var (forged, forgedBody) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/citations:attribute", new { text = "A claim [ID:1].", sources = new[] { new { id = 1, @ref = handle[..^4] + "AAAA" } } });
        var (foreign, foreignBody) = await RetrievalApiHost.SendAsync(other, HttpMethod.Post, "api/v1/citations:attribute", new { text = "A claim [ID:1].", sources = new[] { new { id = 1, @ref = handle } } });

        ((int)forged).Should().BeInRange(400, 499, forgedBody.ToString());
        forgedBody.GetProperty("code").GetString().Should().Be("passage.ref_invalid");
        ((int)foreign).Should().BeInRange(400, 499, foreignBody.ToString());
        foreignBody.GetProperty("code").GetString().Should().BeOneOf("passage.ref_foreign", "passage.ref_invalid");
    }
}
