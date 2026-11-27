using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Conformance.Tests;

/// <summary>The smallest parser: each non-empty line of UTF-8 text a paragraph. It refuses bytes that are not UTF-8.</summary>
internal sealed class LineParser : IDocumentParser
{
    public ParserDescriptor Descriptor { get; } = new() { Id = "kit.lines", DisplayName = "Lines", Version = "1", Formats = ["lines"] };

    public bool CanParse(SourceFileInfo file, ParserOptions options) => Descriptor.Formats.Contains(file.Extension);

    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer.ToArray());
        }
        catch (DecoderFallbackException exception)
        {
            throw new PermanentPortException("The file is not UTF-8 text.", exception);
        }

        progress.Report(new StageProgress("parse", 0.5));
        var blocks = text.Split('\n').Where(line => line.Trim().Length > 0).Select((line, index) => (Block)new ParagraphBlock(line.Trim()) { Order = index }).ToList();
        progress.Report(new StageProgress("parse", 1));
        return new ParsedDocument { Info = new DocumentInfo { SourceFormat = request.File.Extension, ParserId = Descriptor.Id }, Blocks = blocks };
    }
}

/// <summary>The smallest chunker: blocks gathered until the next would pass the budget, a block larger than the budget alone.</summary>
internal sealed class GatheringChunker : IChunker
{
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "kit.gathering", DisplayName = "Gathering" };

    public async IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var budget = options.Settings?.GetProperty("budget").GetInt32() ?? 64;
        var count = options.CountTokens ?? (text => text.Length / 4);
        var texts = new List<(string Text, Position? Position)>();
        var ordinal = 0;
        foreach (var block in document.Blocks)
        {
            await Task.Yield();
            var text = block switch { HeadingBlock heading => heading.Text, ParagraphBlock paragraph => paragraph.Text, ListItemBlock item => item.Text, _ => string.Empty };
            if (texts.Count > 0 && count(string.Join('\n', texts.Select(entry => entry.Text).Append(text))) > budget)
            {
                yield return Make(texts, ordinal++);
                texts.Clear();
            }

            texts.Add((text, block.Position));
        }

        if (texts.Count > 0)
        {
            yield return Make(texts, ordinal);
        }

        Chunk Make(List<(string Text, Position? Position)> parts, int at)
        {
            var text = string.Join('\n', parts.Select(part => part.Text));
            return new Chunk
            {
                Id = Chunk.ComputeId(options.Document, ChunkKind.Text, at, text),
                Kind = ChunkKind.Text,
                Ordinal = at,
                Text = text,
                TokenCount = count(text),
                Positions = [.. parts.Select(part => part.Position).OfType<Position>()],
            };
        }
    }
}

public sealed class LineParserFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new LineParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In("tests/PrismRag.Conformance.Tests/Fixtures/Lines", "*.lines");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("lines", [0xC3, 0x28, 0xFF])];
}

public sealed class GatheringChunkerFixture : ChunkerFixture
{
    public override IChunker Chunker { get; } = new GatheringChunker();

    public override JsonElement? Settings { get; } = JsonDocument.Parse("""{"budget":40}""").RootElement;

    public override int TokenBudget => 40;
}

/// <summary>The parser kit against the smallest parser.</summary>
public sealed class LineParserConformance(LineParserFixture fixture)
    : DocumentParserConformanceTests<LineParserFixture>(fixture), IClassFixture<LineParserFixture>;

/// <summary>The chunker kit against the smallest chunker.</summary>
public sealed class GatheringChunkerConformance(GatheringChunkerFixture fixture)
    : ChunkerConformanceTests<GatheringChunkerFixture>(fixture), IClassFixture<GatheringChunkerFixture>;
