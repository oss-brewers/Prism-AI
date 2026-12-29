using System.Text.Json.Nodes;
using PrismRag.Abstractions.Documents;
using PrismRag.Ingestion.Stages;
using PrismRag.Parity.Tests.Infrastructure;

namespace PrismRag.Parity.Tests.Pipelines;

/// <summary>
/// (a) Each of the thirteen built-in pipelines, with a fixture document suited to it, run by the stage runner (C3.2): the
/// chunks its parse and chunk stages give, each with its id, kind, ordinal, the SHA-256 of its text, its heading path and its pages; with the parser
/// and chunker that ran, the chunker's settings and the parse's warnings. Fixtures: <c>parity/pipelines/{name}.json</c>.
/// </summary>
public sealed class BuiltInPipelineParityTests : IDisposable
{
    /// <summary>The cases: one per built-in pipeline.</summary>
    private static readonly PipelineCase[] _cases =
    [
        new("general", "corpus/documents/arden-field-recorder-warranty.md", "doc_0193f1a0000170008000000000000001"),
        new("one", "corpus/documents/bexley-air-purifier-release-notes.txt", "doc_0193f1a0000170008000000000000002"),
        new("qa", "parity/documents/faq.csv", "doc_0193f1a0000170008000000000000003"),
        new("table", "corpus/documents/bexley-air-purifier-specifications.csv", "doc_0193f1a0000170008000000000000004"),
        new("manual", "corpus/documents/arden-field-recorder-user-guide.docx", "doc_0193f1a0000170008000000000000005"),
        new("paper", "parity/documents/research-paper.md", "doc_0193f1a0000170008000000000000006"),
        new("book", "parity/documents/field-handbook.md", "doc_0193f1a0000170008000000000000007"),
        new("laws", "parity/documents/regulation.txt", "doc_0193f1a0000170008000000000000008"),
        new("presentation", "corpus/documents/bexley-air-purifier-user-guide.pdf", "doc_0193f1a0000170008000000000000009"),
        new("picture", "parity/documents/shelf-label.png", "doc_0193f1a000017000800000000000000a", "The text of the image is read by a scripted layout analyser; no model pack runs."),
        new("audio", "parity/documents/briefing.wav", "doc_0193f1a000017000800000000000000b", "The recording is transcribed by a scripted speech model."),
        new("email", "parity/documents/service-notice.eml", "doc_0193f1a000017000800000000000000c"),
        new("enriched", "corpus/documents/calder-smart-thermostat-user-guide.docx", "doc_0193f1a000017000800000000000000d", "No template names this pipeline: it is resolved as a custom pipeline of a General dataset."),
    ];

    private readonly PluginCatalogue _catalogue = new();

    /// <summary>The names of the pipelines, for the theory.</summary>
    public static TheoryData<string> Pipelines => [.. _cases.Select(pipelineCase => pipelineCase.Pipeline)];

    [Fact]
    public void Every_built_in_pipeline__has_a_case()
    {
        _cases.Select(pipelineCase => pipelineCase.Pipeline).Should().BeEquivalentTo([.. BuiltInStagePlan.Templates, "enriched"]);
    }

    [Theory]
    [MemberData(nameof(Pipelines))]
    public async Task A_pipeline__chunks_its_fixture_document_as_it_did_at_the_fixed_point(string pipeline)
    {
        var pipelineCase = _cases.Single(candidate => candidate.Pipeline == pipeline);
        IPipelineChunkingPath path = new StagePipelineChunkingPath(_catalogue);

        var run = await path.RunAsync(pipelineCase, TestContext.Current.CancellationToken);

        run.Chunks.Should().NotBeEmpty();
        ParityFixture.Verify($"pipelines/{pipeline}.json", Record(pipelineCase, run));
    }

    public void Dispose() => _catalogue.Dispose();

    private static JsonObject Record(PipelineCase pipelineCase, PipelineRun run)
    {
        var record = new JsonObject
        {
            ["pipeline"] = pipelineCase.Pipeline,
            ["document"] = pipelineCase.Document,
            ["documentSha256"] = ParityFixture.Sha256(File.ReadAllBytes(ParityFixture.Fixture(pipelineCase.Document))),
            ["documentId"] = pipelineCase.DocumentId,
        };
        if (pipelineCase.Note is { } note)
        {
            record["note"] = note;
        }

        record["parser"] = run.ParserId;
        record["chunker"] = run.ChunkerId;
        record["chunkerSettings"] = JsonNode.Parse(run.ChunkerSettings.GetRawText());
        record["warnings"] = new JsonArray([.. run.Warnings.Select(code => (JsonNode?)JsonValue.Create(code))]);
        record["chunks"] = new JsonArray([.. run.Chunks.Select(Chunk)]);
        return record;
    }

    private static JsonNode Chunk(Chunk chunk)
    {
        var node = new JsonObject
        {
            ["id"] = chunk.Id,
            ["kind"] = chunk.Kind.ToString(),
            ["ordinal"] = chunk.Ordinal,
            ["textSha256"] = ParityFixture.Sha256(chunk.Text),
            ["headingPath"] = new JsonArray([.. chunk.HeadingPath.Select(heading => (JsonNode?)JsonValue.Create(heading))]),
            ["pages"] = new JsonArray([.. chunk.Pages.Select(page => (JsonNode?)JsonValue.Create(page))]),
        };
        if (chunk.ParentId is { } parent)
        {
            node["parentId"] = parent;
        }

        return node;
    }
}
