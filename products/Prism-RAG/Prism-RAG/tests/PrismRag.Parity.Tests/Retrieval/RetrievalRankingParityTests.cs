using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Parity.Tests.Retrieval;

/// <summary>A question of the fixture corpus.</summary>
internal sealed record CorpusQuestion(string Id, string Question);

/// <summary>A ranked result: the chunk, its document and the parts of its relevance.</summary>
internal sealed record RankedResult(string ChunkId, string Document, double Relevance, double Keyword, double Semantic);

/// <summary>The path under test of <see cref="RetrievalRankingParityTests"/>: a question over the corpus's dataset, ranked.</summary>
internal interface IRetrievalRankingPath
{
    Task<IReadOnlyList<RankedResult>> RankAsync(FixtureCorpus corpus, CorpusQuestion question, CancellationToken cancellationToken);
}

/// <summary>The platform's retrieval service (<c>RetrievalService</c> over <c>RetrievalPipeline</c>) with the dataset's default settings.</summary>
internal sealed class PlatformRetrievalRankingPath : IRetrievalRankingPath
{
    public async Task<IReadOnlyList<RankedResult>> RankAsync(FixtureCorpus corpus, CorpusQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentNullException.ThrowIfNull(question);
        await using var scope = corpus.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IRetrievalService>().RetrieveAsync(new RetrievalRequest(question.Question, [FixtureCorpus.Dataset]), cancellationToken);
        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        return [.. result.Value.Chunks.Select(chunk => new RankedResult(chunk.Id, chunk.DocumentName, chunk.Relevance, chunk.KeywordSimilarity, chunk.SemanticSimilarity))];
    }
}

/// <summary>
/// (e) The retrieval pipeline over the fixture corpus in the in-memory search store, with the hash embedding model: for
/// the first fifty questions of <c>corpus/retrieval.jsonl</c>, the ranked chunk ids, their documents and their scores
/// (relevance, keyword and vector similarity, rounded to six decimals). Fixtures: <c>parity/retrieval/ranking.json</c>,
/// and the corpus's chunks, <c>parity/corpus/chunks.json</c>.
/// </summary>
public sealed class RetrievalRankingParityTests
{
    /// <summary>How many questions are recorded.</summary>
    public const int Questions = 50;

    [Fact]
    public async Task The_corpus__chunks_as_it_did_at_the_fixed_point()
    {
        Assert.SkipWhen(ParityFixture.Recording, "The corpus's chunks are recorded by the corpus itself.");
        var chunked = await FixtureCorpus.ChunkAsync(TestContext.Current.CancellationToken);
        using var corpus = await FixtureCorpus.CreateAsync(TestContext.Current.CancellationToken);

        Lines(chunked).Should().Equal(Lines(corpus.Documents));
    }

    [Fact]
    public async Task Fifty_questions__rank_the_corpus_as_they_did_at_the_fixed_point()
    {
        using var corpus = await FixtureCorpus.CreateAsync(TestContext.Current.CancellationToken);
        IRetrievalRankingPath path = new PlatformRetrievalRankingPath();
        var records = new JsonArray();
        foreach (var question in QuestionsOf())
        {
            var ranked = await path.RankAsync(corpus, question, TestContext.Current.CancellationToken);
            records.Add(new JsonObject
            {
                ["id"] = question.Id,
                ["question"] = question.Question,
                ["results"] = new JsonArray([.. ranked.Select(result => (JsonNode?)new JsonObject
                {
                    ["chunkId"] = result.ChunkId,
                    ["document"] = result.Document,
                    ["relevance"] = ParityFixture.Score(result.Relevance),
                    ["keyword"] = ParityFixture.Score(result.Keyword),
                    ["semantic"] = ParityFixture.Score(result.Semantic),
                })]),
            });
        }

        ParityFixture.Verify("retrieval/ranking.json", new JsonObject
        {
            ["settings"] = "RetrievalSettings.Default",
            ["embedding"] = $"hash, {FixtureCorpus.Dimensions} dimensions",
            ["questions"] = records,
        });
    }

    // Each chunk as the chunker stage stores it, after its document's name and id.
    private static List<string> Lines(IReadOnlyList<CorpusDocument> documents) =>
        [.. documents.SelectMany(document => document.Chunks.Select(chunk => $"{document.Name} {document.Id} {JsonSerializer.Serialize(chunk, JsonSerializerOptions.Web)}"))];

    internal static IReadOnlyList<CorpusQuestion> QuestionsOf() =>
        [.. File.ReadLines(ParityFixture.Fixture("corpus/retrieval.jsonl"))
            .Where(line => line.Length > 0)
            .Take(Questions)
            .Select(line => JsonNode.Parse(line)!)
            .Select(node => new CorpusQuestion(node["id"]!.GetValue<string>(), node["question"]!.GetValue<string>()))];
}
