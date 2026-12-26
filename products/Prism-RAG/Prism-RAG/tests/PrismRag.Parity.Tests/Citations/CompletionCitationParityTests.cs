using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Text;
using PrismRag.Models.Contracts;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Retrieval;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Parity.Tests.Citations;

/// <summary>One recorded turn: the sources the model was given, what it wrote, and how the assistant cites.</summary>
/// <param name="Name">The turn's name.</param>
/// <param name="Mode"><c>knowledge</c> for an answer from retrieved passages, <c>agentic</c> for one whose agent read its evidence with tools.</param>
/// <param name="Citations">Whether the assistant cites (its citations feature).</param>
/// <param name="Sources">The passages, by the numbers the model was told to cite them by.</param>
/// <param name="Output">What the model streamed, piece by piece.</param>
internal sealed record CitationTurn(string Name, string Mode, bool Citations, IReadOnlyList<(int Id, string Text)> Sources, IReadOnlyList<string> Output);

/// <summary>What the completion service makes of a turn's output.</summary>
/// <param name="Answer">The answer as the model's output was kept, before it is cited.</param>
/// <param name="Cited">The cited answer: the text without markers, the spans and the sources they cite.</param>
/// <param name="Inline">The cited answer with <c>[n]</c> markers, as a client that shows them inline gets it.</param>
internal sealed record CitationOutcome(string Answer, CitedAnswer Cited, string Inline);

/// <summary>The path under test of <see cref="CompletionCitationParityTests"/>: a model's output to a cited answer.</summary>
internal interface ICompletionCitationPath
{
    Task<CitationOutcome> CiteAsync(CitationTurn turn, CancellationToken cancellationToken);
}

/// <summary>
/// The completion service's steps from a model's output to the stored answer (<c>CompletionService.cs</c>,
/// <c>Citations.cs</c>): each streamed piece cleaned by its <c>CompletionEventProjector</c>, then the whole cited by
/// <see cref="ICitationService.AttributeAsync"/> with the options its <c>CiteAsync</c> (knowledge) or
/// <c>CiteAgenticAsync</c> (agentic) gives, then rendered inline. The steps before them (retrieval, prompt, model call)
/// and after them (storing the message) are not run: the turn gives the sources and the output.
/// </summary>
internal sealed class PlatformCompletionCitationPath(IServiceProvider services) : ICompletionCitationPath
{
    /// <summary>The embedding model the knowledge's datasets use, which stage B of the citations embeds with.</summary>
    public const string EmbeddingModel = "hash@main@scripted";

    public async Task<CitationOutcome> CiteAsync(CitationTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var answer = PlatformInternals.ProjectAnswer(turn.Output);
        IReadOnlyList<SuppliedSource> sources = [.. turn.Sources.Select(source => new SuppliedSource(source.Id, source.Text) { ChunkId = $"chunk-{source.Id}", DocumentName = $"source-{source.Id}.md" })];
        var options = turn.Mode == "agentic"
            ? new CitationOptions { Enabled = turn.Citations && sources.Count > 0, Similarity = false }
            : new CitationOptions { Enabled = turn.Citations && sources.Count > 0, EmbeddingModel = EmbeddingModel };
        await using var scope = services.CreateAsyncScope();
        var citations = scope.ServiceProvider.GetRequiredService<ICitationService>();
        var cited = await citations.AttributeAsync(answer, sources, options, cancellationToken);
        return new CitationOutcome(answer, cited, citations.RenderInline(cited));
    }
}

/// <summary>
/// (c) The completion service's citations, for twenty recorded turns (the sources, the model's streamed output, the
/// assistant's mode and citations setting): the answer kept, the final text, the cited spans and sources, and the inline
/// rendering. Fixture: <c>parity/citations/turns.json</c>.
/// </summary>
public sealed class CompletionCitationParityTests : IDisposable
{
    private const string Warranty = "The Arden Field Recorder is covered by a 1-year warranty from the date of purchase.";
    private const string Pairing = "To pair the Arden Field Recorder with the Arden Home app, hold the pairing button for 3 seconds until the light flashes blue.";
    private const string Firmware = "Firmware 2.0.0 for the Arden Field Recorder was released in January 2026.";
    private const string Filter = "Replace the cartridge of the Kelsall Water Filter every 6 months or after 1000 litres.";

    private static readonly (int, string)[] _three = [(1, Warranty), (2, Pairing), (3, Firmware)];

    private static readonly CitationTurn[] _turns =
    [
        new("one-marker", "knowledge", true, _three, ["The recorder has a 1-year warranty from the date of purchase [ID:1]."]),
        new("markers-side-by-side", "knowledge", true, _three, ["Hold the pairing button for 3 seconds [ID:2][ID:1]. The warranty runs for a year [ID:1]."]),
        new("several-in-one-bracket", "knowledge", true, _three, ["Pair it by holding the button for 3 seconds, and it is covered for a year [ID:1, ID:2]."]),
        new("bare-number", "knowledge", true, _three, ["Firmware 2.0.0 came out in January 2026 [3]."]),
        new("unknown-source", "knowledge", true, _three, ["The recorder is waterproof to 30 metres [ID:7]. Its warranty lasts a year [ID:1]."]),
        new("similarity", "knowledge", true, _three, ["To pair the Arden Field Recorder with the Arden Home app, hold the pairing button for 3 seconds until the light flashes blue."]),
        new("unrelated-sentence", "knowledge", true, _three, ["Bread rises faster in a warm kitchen than in a cold one, as every baker knows."]),
        new("marker-in-code-block", "knowledge", true, _three, ["Use this request:\n\n```\nGET /devices/[1]/pair\n```\n\nThe button is held for 3 seconds [ID:2]."]),
        new("marker-in-inline-code", "knowledge", true, _three, ["Call `pair([2])` and hold the button for 3 seconds [ID:2]."]),
        new("table", "knowledge", true, _three, ["| Item | Value |\n|---|---|\n| Warranty | 1 year [1] |\n| Pairing | 3 seconds [2] |\n\nBoth come from the manual [ID:1][ID:2]."]),
        new("footnote-and-list", "knowledge", true, _three, ["Two facts matter:\n\n1. [2] Hold the pairing button for 3 seconds.\n2. The warranty runs for a year.[1]\n\n[1]: The warranty leaflet."]),
        new("link", "knowledge", true, _three, ["See [1](https://example.org/manual) for the pairing steps, which take 3 seconds [ID:2]."]),
        new("citations-off", "knowledge", false, _three, ["The warranty runs for a year [ID:1]. Pairing takes 3 seconds [ID:2]."]),
        new("no-sources", "knowledge", true, [], ["I could not find that in the knowledge base [ID:1]."]),
        new("agentic", "agentic", true, _three, ["The firmware was updated to 2.0.0 in January 2026 [ID:3]. To pair the Arden Field Recorder with the Arden Home app, hold the pairing button for 3 seconds until the light flashes blue."]),
        new("marker-split-across-pieces", "knowledge", true, _three, ["The warranty runs for one year ", "[ID:", "1] and pairing takes three seconds [I", "D:2]."]),
        new("control-characters", "knowledge", true, _three, ["The warranty\u0007 runs for a year [ID:1].\u0000 Pairing\ttakes 3 seconds [ID:2].\r\n"]),
        new("mixed", "knowledge", true, [(1, Warranty), (2, Pairing), (3, Firmware), (4, Filter)], ["The Arden recorder has a 1-year warranty [ID:1]. ", "Replace the cartridge of the Kelsall Water Filter every 6 months or after 1000 litres. ", "Firmware 2.0.0 was released in January 2026 [ID:3]."]),
        new("lower-case-id", "knowledge", true, _three, ["Hold the button for 3 seconds until the light flashes blue [id: 2]."]),
        new("marker-at-sentence-start", "knowledge", true, _three, ["The warranty lasts a year. [ID:1] Pairing takes 3 seconds. [ID:2]"]),
    ];

    private readonly ServiceProvider _services;

    public CompletionCitationParityTests()
    {
        var services = new ServiceCollection();
        var models = new CorpusModels(FixtureCorpus.Dimensions);
        services.AddSingleton<IPlatformModelResolver>(models);
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(models);
        services.AddSingleton(new AnalyzerRegistry([new StandardTextAnalyzer()]));
        services.AddRetrievalModule(new ConfigurationBuilder().Build());
        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task Twenty_turns__are_cited_as_they_were_at_the_fixed_point()
    {
        _turns.Should().HaveCount(20);
        ICompletionCitationPath path = new PlatformCompletionCitationPath(_services);
        var records = new JsonArray();
        foreach (var turn in _turns)
        {
            var outcome = await path.CiteAsync(turn, TestContext.Current.CancellationToken);
            records.Add(new JsonObject
            {
                ["turn"] = turn.Name,
                ["mode"] = turn.Mode,
                ["citations"] = turn.Citations,
                ["sources"] = new JsonArray([.. turn.Sources.Select(source => (JsonNode?)new JsonObject { ["id"] = source.Id, ["text"] = source.Text })]),
                ["output"] = new JsonArray([.. turn.Output.Select(piece => (JsonNode?)JsonValue.Create(piece))]),
                ["answer"] = outcome.Answer,
                ["text"] = outcome.Cited.Text,
                ["spans"] = new JsonArray([.. outcome.Cited.Citations.Select(span => (JsonNode?)new JsonObject
                {
                    ["start"] = span.Start,
                    ["end"] = span.End,
                    ["sources"] = new JsonArray([.. span.Sources.Select(id => (JsonNode?)JsonValue.Create(id))]),
                })]),
                ["citedSources"] = new JsonArray([.. outcome.Cited.Sources.Select(source => (JsonNode?)new JsonObject { ["id"] = source.Id, ["chunkId"] = source.ChunkId })]),
                ["inline"] = outcome.Inline,
            });
        }

        ParityFixture.Verify("citations/turns.json", new JsonObject { ["embedding"] = $"hash, {FixtureCorpus.Dimensions} dimensions", ["turns"] = records });
    }

    public void Dispose() => _services.Dispose();
}
