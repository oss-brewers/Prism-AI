using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>The fixture of <c>TCK-CHUNKER</c>.</summary>
public abstract class ChunkerFixture : ConformanceFixture
{
    /// <summary>The chunker under test.</summary>
    public abstract IChunker Chunker { get; }

    /// <summary>The settings that give the chunker the token budget <see cref="TokenBudget"/>.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>The most tokens a chunk may have with <see cref="Settings"/>, unless one block alone is larger.</summary>
    public abstract int TokenBudget { get; }

    /// <summary>The share of a chunk that may repeat the end of the one before it, from 0 to 1.</summary>
    public virtual double Overlap => 0;

    /// <summary>True for a chunker that starts a chunk's text with its heading path, as the title chunker does; the kit leaves that line out of what it counts.</summary>
    public virtual bool PrefixesHeadingPath => false;

    /// <summary>How many words a chunk of this chunker adds to its blocks' own, such as the labels <c>Question:</c> and <c>Answer:</c>.</summary>
    public virtual int WordsAddedPerChunk => 0;

    /// <summary>How tokens are counted: whitespace-separated words unless the fixture says otherwise.</summary>
    public virtual Func<string, int> CountTokens { get; } = text => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>The documents the kit chunks. The kit's own unless a fixture has better ones.</summary>
    public virtual IReadOnlyList<ParsedDocument> Documents { get; } = ChunkerSamples.Documents;
}

/// <summary>The documents the chunker kit uses unless a fixture gives others.</summary>
public static class ChunkerSamples
{
    private static readonly DocumentInfo _info = new() { SourceFormat = "md", ParserId = "kit" };

    /// <summary>A document of headings and paragraphs of many sizes, one block larger than any budget, and positioned blocks.</summary>
    public static IReadOnlyList<ParsedDocument> Documents { get; } =
    [
        new ParsedDocument
        {
            Info = _info,
            Blocks =
            [
                new HeadingBlock(1, "Solar energy") { Order = 0 },
                new ParagraphBlock(Words("sun", 12)) { Order = 1, Position = new Position(0, new BoundingBox(10, 10, 200, 40)) },
                new ParagraphBlock(Words("panel", 30)) { Order = 2, Position = new Position(0, new BoundingBox(10, 50, 200, 90)) },
                new HeadingBlock(2, "Storage") { Order = 3 },
                new ParagraphBlock(Words("battery", 5)) { Order = 4, Position = new Position(1, new BoundingBox(10, 10, 200, 20)) },
                new ParagraphBlock(Words("grid", 400)) { Order = 5 },
                new ListItemBlock(0, Ordered: false, Words("item", 3)) { Order = 6 },
                new ListItemBlock(0, Ordered: false, Words("other", 3)) { Order = 7 },
            ],
        },
        new ParsedDocument { Info = _info, Blocks = [new ParagraphBlock("one short paragraph") { Order = 0 }] },
    ];

    private static string Words(string stem, int count) => string.Join(' ', Enumerable.Range(0, count).Select(index => $"{stem}{index}"));
}

/// <summary>
/// <c>TCK-CHUNKER</c> (design document 03, section 12): what every chunker must do. Chunks keep to the token budget
/// unless a single indivisible block is larger; no word of the text is lost, and none is repeated beyond the
/// overlap; ids are deterministic and equal to <see cref="Chunk.ComputeId"/>; the positions of the blocks a chunk is
/// made from are carried.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the chunker.</typeparam>
public abstract class ChunkerConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : ChunkerFixture
{
    private static readonly DocumentId _document = DocumentId.New();

    [Fact]
    public async Task Budget__chunks_keep_to_it_unless_one_block_alone_is_larger()
    {
        foreach (var document in Fixture.Documents)
        {
            var largest = document.Blocks.Max(block => Fixture.CountTokens(Text(block)));
            foreach (var chunk in await ChunkAsync(document))
            {
                Fixture.CountTokens(Body(chunk)).Should().BeLessThanOrEqualTo(Math.Max(Fixture.TokenBudget, largest), "a chunk keeps to the budget, or holds one block that is larger alone");
                chunk.Text.Should().NotBeNullOrWhiteSpace();
            }
        }
    }

    [Fact]
    public async Task Content__no_word_is_lost_and_none_repeated_beyond_the_overlap()
    {
        foreach (var document in Fixture.Documents)
        {
            var all = await ChunkAsync(document);

            // A child chunk repeats a part of its parent, which is what it is for: it is checked against its parent instead.
            var chunks = all.Where(chunk => chunk.Kind != ChunkKind.Child).ToList();
            foreach (var child in all.Where(chunk => chunk.Kind == ChunkKind.Child))
            {
                chunks.Should().Contain(parent => parent.Id == child.ParentId && parent.Text.Contains(child.Text, StringComparison.Ordinal), "a child is a part of its parent");
            }

            var source = document.Blocks.SelectMany(block => Words(Text(block))).ToList();
            var chunked = chunks.SelectMany(chunk => Words(Body(chunk))).ToList();

            if (source.Count > 0)
            {
                chunks.SelectMany(chunk => Words(chunk.Text)).Should().Contain(source.Distinct(), "every word of the document is in a chunk");
            }

            chunked.Count.Should().BeLessThanOrEqualTo((int)Math.Ceiling(source.Count * (1 + Fixture.Overlap)) + (chunks.Count * (1 + Fixture.WordsAddedPerChunk)), "words repeat only by the overlap");
        }
    }

    [Fact]
    public async Task Ids__are_deterministic_and_computed_from_the_chunk()
    {
        foreach (var document in Fixture.Documents)
        {
            var first = await ChunkAsync(document);
            var second = await ChunkAsync(document);

            second.Select(chunk => chunk.Id).Should().Equal(first.Select(chunk => chunk.Id));
            first.Select(chunk => chunk.Id).Should().OnlyHaveUniqueItems();
            first.Should().OnlyContain(chunk => chunk.Id == Chunk.ComputeId(_document, chunk.Kind, chunk.Ordinal, chunk.Text));
            first.Select(chunk => chunk.Ordinal).Should().BeInAscendingOrder();
        }
    }

    [Fact]
    public async Task Positions__of_the_blocks_a_chunk_is_made_from_are_carried()
    {
        foreach (var document in Fixture.Documents)
        {
            var positioned = document.Blocks.Where(block => block.Position is not null).ToList();
            var chunks = await ChunkAsync(document);

            foreach (var block in positioned)
            {
                var holder = chunks.FirstOrDefault(chunk => Words(Text(block)).All(Words(chunk.Text).Contains));
                holder?.Positions.Should().Contain(block.Position!, "a chunk carries the position of a block it holds whole");
            }
        }
    }

    /// <summary>The text of a block, as a chunker sees it.</summary>
    protected static string Text(Block block) => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        ListItemBlock item => item.Text,
        CodeBlock code => code.Text,
        HeaderFooterBlock running => running.Text,
        MediaSegmentBlock segment => segment.Text,
        TableBlock table => string.Join(' ', table.Cells.Select(cell => cell.Text)),
        RecordBlock record => string.Join(' ', record.Fields.Select(field => $"{field.Key} {field.Value}")),
        FormulaBlock formula => formula.Text ?? formula.Latex,
        FigureBlock figure => figure.Caption ?? string.Empty,
        _ => string.Empty,
    };

    // A label such as "Name:" or a record's "value;" counts as the word itself, and the hashes of a Markdown heading as none.
    private static IEnumerable<string> Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.TrimEnd(':', ';', '#')).Where(word => word.Length > 0);

    // The text of a chunk without the heading path a chunker of that kind starts it with.
    private string Body(Chunk chunk)
    {
        var path = string.Join(" > ", chunk.HeadingPath);
        return Fixture.PrefixesHeadingPath && path.Length > 0 && chunk.Text.StartsWith(path + "\n", StringComparison.Ordinal) ? chunk.Text[(path.Length + 1)..] : chunk.Text;
    }

    private async Task<List<Chunk>> ChunkAsync(ParsedDocument document)
    {
        var chunks = new List<Chunk>();
        var options = new ChunkerOptions(_document) { Settings = Fixture.Settings, CountTokens = Fixture.CountTokens };
        await foreach (var chunk in Fixture.Chunker.ChunkAsync(document, options, Cancellation))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }
}
