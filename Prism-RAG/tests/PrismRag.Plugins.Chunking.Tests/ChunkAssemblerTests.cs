using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Chunking.Tests;

[Trait("Category", "Unit")]
public sealed class ChunkAssemblerTests
{
    private static IReadOnlyList<AssembledChunk> Assemble(TokenChunkerOptions options, params int[] sizes)
    {
        var (segments, pieces) = Samples.Pieces(sizes);
        return new ChunkAssembler(options, Samples.Words).Assemble(segments, pieces);
    }

    private static IEnumerable<int> Sizes(AssembledChunk chunk) => chunk.Pieces.Select(piece => piece.Tokens);

    [Fact]
    public void Pieces__are_merged_up_to_the_target()
    {
        var chunks = Assemble(Samples.Settings(size: 64), 20, 20, 20, 20, 30, 34);

        chunks.Select(chunk => Sizes(chunk).Sum()).Should().Equal(60, 50, 34);
        chunks.Should().OnlyContain(chunk => chunk.Kind == ChunkKind.Text && chunk.Overlap == 0);
    }

    [Fact]
    public void A_chunk_never_exceeds_the_target__unless_one_piece_is_larger()
    {
        var chunks = Assemble(Samples.Settings(size: 64), 10, 100, 10, 64);

        chunks.Select(chunk => Sizes(chunk).ToList()).Should().BeEquivalentTo(new[] { new[] { 10 }, new[] { 100 }, new[] { 10 }, new[] { 64 } }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void An_overlap_of_20_percent__repeats_whole_trailing_pieces_of_about_a_fifth_of_the_tokens()
    {
        var chunks = Assemble(Samples.Settings(size: 100, overlap: 20), [.. Enumerable.Repeat(10, 30)]);

        chunks.Skip(1).Should().AllSatisfy(chunk =>
        {
            chunk.Overlap.Should().Be(2);
            Sizes(chunk).Take(chunk.Overlap).Sum().Should().Be(20);
        });
        chunks.Zip(chunks.Skip(1)).Should().AllSatisfy(pair => pair.Second.Pieces.Take(pair.Second.Overlap).Should().Equal(pair.First.Pieces.TakeLast(2)));
        chunks.SelectMany(chunk => chunk.OwnPieces).Select(piece => piece.Segment).Should().Equal(Enumerable.Range(0, 30));
    }

    [Fact]
    public void An_overlap_takes_at_least_one_piece__when_it_is_no_more_than_half_the_target()
    {
        var one = Assemble(Samples.Settings(size: 100, overlap: 10), 50, 30, 60);
        var none = Assemble(Samples.Settings(size: 100, overlap: 10), 60, 51, 40);

        Sizes(one[1]).Should().Equal(30, 60);
        one[1].Overlap.Should().Be(1);
        none.Select(chunk => Sizes(chunk).ToList()).Should().BeEquivalentTo(new[] { new[] { 60 }, new[] { 51, 40 } }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void A_repeat_is_dropped__when_the_next_piece_would_not_fit_beside_it()
    {
        var chunks = Assemble(Samples.Settings(size: 64, overlap: 20), 30, 30, 60);

        chunks.Should().HaveCount(2);
        chunks[1].Overlap.Should().Be(0);
        Sizes(chunks[1]).Should().Equal(60);
    }

    [Fact]
    public void Overlap_0__shares_nothing()
    {
        var chunks = Assemble(Samples.Settings(size: 30, overlap: 0), 10, 10, 10, 10, 10, 10);

        chunks.Should().HaveCount(2).And.OnlyContain(chunk => chunk.Overlap == 0);
    }

    [Fact]
    public void A_table__is_a_chunk_of_its_own__with_its_context_in_the_index_text_only()
    {
        var segments = new List<Segment>
        {
            new(SegmentKind.Splittable, "paragraph", "one two three four", null, []),
            new(SegmentKind.Table, "table", "A\tB", null, [], Html: "<table/>"),
            new(SegmentKind.Splittable, "paragraph", "five six seven", null, []),
            new(SegmentKind.Figure, "figure", "A chart", null, [], ImageId: "img"),
            new(SegmentKind.Atomic, "code", "x = 1", null, []),
        };
        var pieces = segments.Select((segment, index) => new Piece(segment.Text, index, true, Samples.Words(segment.Text))).ToList();

        var withWindow = new ChunkAssembler(Samples.Settings(size: 64, overlap: 20, tableWindow: 2, imageWindow: 100), Samples.Words).Assemble(segments, pieces);
        var without = new ChunkAssembler(Samples.Settings(size: 64), Samples.Words).Assemble(segments, pieces);

        withWindow.Select(chunk => chunk.Kind).Should().Equal(ChunkKind.Text, ChunkKind.Table, ChunkKind.Text, ChunkKind.Figure, ChunkKind.Text);
        withWindow.Should().OnlyContain(chunk => chunk.Overlap == 0);
        withWindow[1].Text.Should().Be("A\tB");
        withWindow[1].IndexText.Should().Be("three four\nA\tB\nfive six");
        withWindow[3].IndexText.Should().Be("one two three four five six seven\nA chart\nx = 1");
        without[1].IndexText.Should().BeNull();
    }

    [Fact]
    public void Pieces_of_one_segment__are_joined_as_they_were__and_a_new_segment_starts_on_a_new_line()
    {
        var pieces = new[]
        {
            new Piece("Hello! ", 0, true, 1),
            new Piece("World.", 0, false, 1),
            new Piece("Next", 1, true, 1),
        };

        AssembledChunk.Join(pieces).Should().Be("Hello! World.\nNext");
    }

    [Fact]
    public void A_heading_that_would_end_a_chunk__starts_the_next_one_beside_its_text()
    {
        var (paragraphs, pieces) = Samples.Pieces(40, 5, 30, 5, 50);
        var segments = paragraphs.Select((segment, index) => index % 2 == 1 ? segment with { BlockType = "heading" } : segment).ToList();

        var chunks = new ChunkAssembler(Samples.Settings(size: 64), Samples.Words).Assemble(segments, pieces);

        chunks.Select(chunk => Sizes(chunk).ToList()).Should().BeEquivalentTo(new[] { new[] { 40 }, new[] { 5, 30 }, new[] { 5, 50 } }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void Headings_alone_in_a_chunk__stay_where_they_are()
    {
        var (paragraphs, pieces) = Samples.Pieces(5, 5, 60);
        var segments = paragraphs.Select((segment, index) => index < 2 ? segment with { BlockType = "heading" } : segment).ToList();

        var chunks = new ChunkAssembler(Samples.Settings(size: 64), Samples.Words).Assemble(segments, pieces);

        chunks.Select(chunk => Sizes(chunk).ToList()).Should().BeEquivalentTo(new[] { new[] { 5, 5 }, new[] { 60 } }, options => options.WithStrictOrdering());
    }
}
