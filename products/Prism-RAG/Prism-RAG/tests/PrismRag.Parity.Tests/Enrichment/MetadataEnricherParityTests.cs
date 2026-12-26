using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.Plugins.Enrichment;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Parity.Tests.Enrichment;

/// <summary>A document's chunks, the dataset's metadata settings and the model's scripted answers.</summary>
/// <param name="Name">The case's name, which names its part of the fixture.</param>
/// <param name="Document">The fixture document, relative to <c>tests/fixtures</c>; its paragraphs are the chunks.</param>
/// <param name="Settings">The enricher's settings: the fields, the built-in fields, the samples.</param>
/// <param name="Answers">What the model answers, call after call; none when no call is expected.</param>
/// <param name="ExistingMetadata">Metadata the first chunk already carries, which the enricher keeps beside its own.</param>
internal sealed record MetadataCase(string Name, string Document, string Settings, IReadOnlyList<string> Answers, string? ExistingMetadata = null);

/// <summary>What the enricher wrote and said.</summary>
/// <param name="Metadata">The <c>metadata</c> field of each chunk after the enrichment, by chunk id; null for a chunk it left alone.</param>
/// <param name="Warnings">The codes of its warnings, in order.</param>
/// <param name="ModelCalls">How many requests the model received.</param>
internal sealed record MetadataOutcome(IReadOnlyList<(string ChunkId, JsonNode? Metadata)> Metadata, IReadOnlyList<string> Warnings, int ModelCalls);

/// <summary>The path under test of <see cref="MetadataEnricherParityTests"/>: a document's chunks through the metadata enrichment.</summary>
internal interface IMetadataEnrichmentPath
{
    Task<MetadataOutcome> EnrichAsync(MetadataCase metadataCase, IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken);
}

/// <summary>The platform's metadata enricher (<c>DocumentEnrichers.cs</c>), given the whole document as its one batch, as the transformer stage gives a whole-document enricher.</summary>
internal sealed class PlatformMetadataEnrichmentPath : IMetadataEnrichmentPath
{
    public async Task<MetadataOutcome> EnrichAsync(MetadataCase metadataCase, IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadataCase);
        ArgumentNullException.ThrowIfNull(chunks);
        var model = new ScriptedChatClient();
        foreach (var answer in metadataCase.Answers)
        {
            model.Reply(answer);
        }

        var context = new ParityEnrichmentContext(Path.GetFileName(metadataCase.Document), metadataCase.Settings, model);
        await new MetadataEnricher().EnrichAsync(context, chunks, cancellationToken);
        return new MetadataOutcome(
            [.. chunks.Select(chunk => (chunk.Id, chunk.Fields.TryGetValue("metadata", out var metadata) ? Canonical(metadata) : null))],
            [.. context.Warnings.Select(warning => warning.Code)],
            model.Requests.Count);
    }

    // A value as JSON with the keys of every object in ordinal order, so that the record does not depend on the order of a dictionary.
    private static JsonNode? Canonical(object? value) => value switch
    {
        null => null,
        JsonElement element => Sorted(JsonNode.Parse(element.GetRawText())),
        IDictionary dictionary => new JsonObject([.. dictionary.Keys.Cast<object>().Select(key => key.ToString()!).Order(StringComparer.Ordinal).Select(key => KeyValuePair.Create(key, Canonical(dictionary[key])))]),
        string or bool or double or int or long => JsonValue.Create(value),
        IEnumerable items => new JsonArray([.. items.Cast<object?>().Select(Canonical)]),
        _ => Sorted(JsonSerializer.SerializeToNode(value)),
    };

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject value => new JsonObject([.. value.OrderBy(property => property.Key, StringComparer.Ordinal).Select(property => KeyValuePair.Create(property.Key, Sorted(property.Value?.DeepClone())))]),
        JsonArray value => new JsonArray([.. value.Select(item => Sorted(item?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}

/// <summary>An enrichment context in memory: a fixed document, a cache in a dictionary, and the warnings it is given.</summary>
internal sealed class ParityEnrichmentContext(string documentName, string settings, IChatClient? chat) : EnrichmentContext
{
    private readonly ConcurrentDictionary<ContentHash, string> _cache = new();

    public ConcurrentQueue<StageWarning> Warnings { get; } = new();

    public override WorkspaceId Workspace { get; } = WorkspaceId.Parse("ws_0193f1a0000070008000000000000001");

    public override DatasetId Dataset { get; } = DatasetId.Parse("ds_0193f1a0000270008000000000000001");

    public override DocumentId Document { get; } = DocumentId.Parse("doc_0193f1a0000270008000000000000001");

    public override string DocumentName => documentName;

    public override DateTimeOffset DocumentUpdatedAt => PluginCatalogue.Now;

    public override JsonElement? Settings { get; } = JsonElement.Parse(settings).Clone();

    public override IChatClient? ChatModel => chat;

    public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

    public override void Warn(StageWarning warning) => Warnings.Enqueue(warning);

    public override ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken) => ValueTask.FromResult(_cache.TryGetValue(key, out var value) ? value : null);

    public override ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken)
    {
        _cache[key] = value;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// (b) The metadata enricher, for fixture documents with the dataset's field definitions and the model's scripted
/// answers: the <c>metadata</c> it wrote to each chunk, its warnings and the calls it made. Fixture:
/// <c>parity/enrichment/metadata.json</c>.
/// </summary>
public sealed class MetadataEnricherParityTests
{
    private const string ProductFields = """
        {"fields":[
          {"name":"product","description":"The product the document is about","type":"text"},
          {"name":"warranty_years","description":"How many years the warranty runs","type":"number"},
          {"name":"category","description":"The kind of document","type":"text","values":["warranty","guide","release notes","specification"]}
        ],"builtIn":["file_name","update_time"]}
        """;

    private const string ReleaseFields = """
        {"fields":[
          {"name":"released","description":"When the release came out","type":"date"},
          {"name":"security_fix","description":"Whether the release fixes a security problem","type":"boolean"},
          {"name":"areas","description":"The areas the release changes","type":"list","values":["battery","pairing","display","firmware"]},
          {"name":"version","type":"text"}
        ],"builtIn":["file_name"],"samples":2}
        """;

    private static readonly MetadataCase[] _cases =
    [
        new("warranty", "corpus/documents/arden-field-recorder-warranty.md", ProductFields, ["""{"product":"Arden Field Recorder","warranty_years":1,"category":"warranty"}"""]),
        new("coerced", "corpus/documents/bexley-air-purifier-release-notes.txt", ReleaseFields, ["""{"released":"14 March 2026","security_fix":"yes","areas":["Battery","pairing","speakers"],"version":"2.1.0","extra":true}"""]),
        new("rejected", "corpus/documents/bexley-air-purifier-warranty.md", ProductFields, ["""{"product":"Bexley Air Purifier","warranty_years":"two","category":"leaflet"}"""]),
        new("fenced", "parity/documents/regulation.txt", """{"fields":[{"name":"chapters","type":"number"},{"name":"topic","type":"text","values":["safety","fees","bookings"]}]}""", ["```json\n{\"chapters\": \"3\", \"topic\": \"Safety\"}\n```"]),
        new("malformed", "parity/documents/field-handbook.md", ProductFields, ["I cannot tell from these passages.", "Still no JSON, sorry."]),
        new("built-in-only", "parity/documents/research-paper.md", """{"builtIn":["file_name","update_time"]}""", []),
        new("merged", "corpus/documents/calder-smart-thermostat-warranty.md", ProductFields, ["""{"product":"Calder Smart Thermostat","warranty_years":null,"category":"warranty"}"""], """{"region":"EU","category":"draft"}"""),
    ];

    [Fact]
    public async Task The_metadata_enricher__writes_the_fields_it_wrote_at_the_fixed_point()
    {
        IMetadataEnrichmentPath path = new PlatformMetadataEnrichmentPath();
        var records = new JsonArray();
        foreach (var metadataCase in _cases)
        {
            var chunks = await ChunksAsync(metadataCase);
            var outcome = await path.EnrichAsync(metadataCase, chunks, TestContext.Current.CancellationToken);
            records.Add(new JsonObject
            {
                ["case"] = metadataCase.Name,
                ["document"] = metadataCase.Document,
                ["settings"] = JsonNode.Parse(metadataCase.Settings),
                ["answers"] = new JsonArray([.. metadataCase.Answers.Select(answer => (JsonNode?)JsonValue.Create(answer))]),
                ["existingMetadata"] = metadataCase.ExistingMetadata is { } existing ? JsonNode.Parse(existing) : null,
                ["modelCalls"] = outcome.ModelCalls,
                ["warnings"] = new JsonArray([.. outcome.Warnings.Select(code => (JsonNode?)JsonValue.Create(code))]),
                ["chunks"] = new JsonArray([.. outcome.Metadata.Select(entry => (JsonNode?)new JsonObject { ["id"] = entry.ChunkId, ["metadata"] = entry.Metadata })]),
            });
        }

        ParityFixture.Verify("enrichment/metadata.json", new JsonObject { ["enricher"] = "metadata", ["cases"] = records });
    }

    // The document's paragraphs as chunks, numbered in order: the input of the enrichment, not what is recorded.
    private static async Task<IReadOnlyList<Chunk>> ChunksAsync(MetadataCase metadataCase)
    {
        var text = await File.ReadAllTextAsync(ParityFixture.Fixture(metadataCase.Document), TestContext.Current.CancellationToken);
        var paragraphs = text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var chunks = paragraphs.Select((paragraph, ordinal) => new Chunk { Id = $"{metadataCase.Name}-{ordinal}", Kind = ChunkKind.Text, Ordinal = ordinal, Text = paragraph }).ToList();
        if (metadataCase.ExistingMetadata is { } existing)
        {
            chunks[0].Fields["metadata"] = JsonElement.Parse(existing).Clone();
        }

        return chunks;
    }
}
