using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking.Tests;

/// <summary>Documents, options and a word counter for the chunker tests.</summary>
internal static class Samples
{
    public static readonly DocumentInfo Info = new() { SourceFormat = "md", ParserId = "test" };

    /// <summary>One token per whitespace-separated word.</summary>
    public static int Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static ParsedDocument Document(params Block[] blocks) => new() { Info = Info, Blocks = blocks };

    public static ParagraphBlock Paragraph(int order, string text, Position? position = null) => new(text) { Order = order, Position = position };

    /// <summary>A paragraph of numbered sentences of five words each.</summary>
    public static ParsedDocument Sentences(int count) => Document(Paragraph(0, string.Join(' ', Enumerable.Range(0, count).Select(number => string.Create(CultureInfo.InvariantCulture, $"Sentence {number} has five words.")))));

    public static ChunkerOptions Options(string? settings = null, int? limit = null, DocumentId? document = null) => new(document ?? Document0)
    {
        Settings = settings is null ? null : JsonDocument.Parse(settings).RootElement,
        CountTokens = Words,
        EmbeddingInputLimit = limit,
    };

    public static readonly DocumentId Document0 = DocumentId.New();

    public static async Task<List<Chunk>> ChunkAsync(IChunker chunker, ParsedDocument document, ChunkerOptions options)
    {
        var chunks = new List<Chunk>();
        await foreach (var chunk in chunker.ChunkAsync(document, options, TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    public static TokenChunkerOptions Settings(int size = 64, int overlap = 0, int tableWindow = 0, int imageWindow = 0) => new(size, overlap, TokenChunkerOptions.DefaultDelimiters, tableWindow, imageWindow);

    /// <summary>Pieces of one segment each, of the given word counts, made of numbered words.</summary>
    public static (IReadOnlyList<Segment> Segments, IReadOnlyList<Piece> Pieces) Pieces(params int[] sizes)
    {
        var segments = new List<Segment>();
        var pieces = new List<Piece>();
        var word = 0;
        foreach (var size in sizes)
        {
            var text = string.Join(' ', Enumerable.Range(word, size).Select(number => string.Create(CultureInfo.InvariantCulture, $"w{number}")));
            word += size;
            segments.Add(new Segment(SegmentKind.Splittable, "paragraph", text, null, []));
            pieces.Add(new Piece(text, segments.Count - 1, StartsSegment: true, size));
        }

        return (segments, pieces);
    }
}
