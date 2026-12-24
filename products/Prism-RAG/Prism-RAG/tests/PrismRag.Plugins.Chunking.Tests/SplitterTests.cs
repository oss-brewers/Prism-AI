namespace PrismRag.Plugins.Chunking.Tests;

[Trait("Category", "Unit")]
public sealed class DelimiterSplitterTests
{
    [Fact]
    public void Single_character_delimiters__split_and_stay_with_the_piece_before()
    {
        var pieces = DelimiterSplitter.Parse("\n!?").Split("One!Two?Three\nFour");

        pieces.Should().Equal("One!", "Two?", "Three\n", "Four");
    }

    [Fact]
    public void A_back_quoted_delimiter__is_one_string_of_several_characters()
    {
        var splitter = DelimiterSplitter.Parse("`##`;");

        splitter.Delimiters.Should().Equal("##", ";");
        splitter.Split("a##b#c;d##").Should().Equal("a##", "b#c;", "d##");
    }

    [Fact]
    public void The_delimiter_listed_first__wins_where_two_match()
    {
        DelimiterSplitter.Parse("#`##`").Split("a##b").Should().Equal("a##", "b");
        DelimiterSplitter.Parse("`#x`#").Split("a#xb#c").Should().Equal("a#x", "b#", "c");
    }

    [Fact]
    public void Consecutive_delimiters__stay_together_with_the_piece_before()
    {
        DelimiterSplitter.Parse("!\n").Split("Stop!!\n\nGo").Should().Equal("Stop!!\n\n", "Go");
        DelimiterSplitter.Parse("!").Split("!!start").Should().Equal("!!", "start");
    }

    [Fact]
    public void Text_without_a_delimiter__is_one_piece__and_the_pieces_join_to_the_text()
    {
        DelimiterSplitter.Parse("!").Split("no delimiter here").Should().Equal("no delimiter here");
        DelimiterSplitter.Parse("!").Split(string.Empty).Should().BeEmpty();
        DelimiterSplitter.Parse(string.Empty).Split("a!b").Should().Equal("a!b");
        string.Concat(DelimiterSplitter.Parse(TokenChunkerOptions.DefaultDelimiters).Split("一。二！three?\nfour")).Should().Be("一。二！three?\nfour");
    }

    [Theory]
    [InlineData("`##")]
    [InlineData("a``b")]
    public void A_back_quote_left_open_or_enclosing_nothing__is_rejected(string delimiters)
    {
        DelimiterSplitter.TryParse(delimiters, out var splitter, out var error).Should().BeFalse();
        splitter.Should().BeNull();
        FluentActions.Invoking(() => DelimiterSplitter.Parse(delimiters)).Should().Throw<FormatException>().WithMessage(error);
    }
}

[Trait("Category", "Unit")]
public sealed class OversizeSplitterTests
{
    [Fact]
    public void A_piece_above_the_limit__is_split_at_sentence_boundaries()
    {
        var parts = OversizeSplitter.Split("One two three. Four five six. Seven eight nine. Ten.", 6, Samples.Words);

        parts.Should().Equal("One two three. Four five six. ", "Seven eight nine. Ten.");
        string.Concat(parts).Should().Be("One two three. Four five six. Seven eight nine. Ten.");
    }

    [Fact]
    public void A_sentence_above_the_limit__is_split_at_spaces_within_the_limit()
    {
        var parts = OversizeSplitter.Split("a b c d e f g h i j", 4, Samples.Words);

        parts.Should().Equal("a b c d ", "e f g h ", "i j");
        parts.Should().AllSatisfy(part => Samples.Words(part).Should().BeLessThanOrEqualTo(4));
    }

    [Fact]
    public void A_run_without_spaces__is_split_at_the_limit_itself()
    {
        var parts = OversizeSplitter.Split("abcdefghij", 4, text => text.Length);

        parts.Should().Equal("abcd", "efgh", "ij");
        OversizeSplitter.Split("ab😀cd", 3, text => text.Length).Should().Equal("ab", "😀c", "d");
    }

    [Fact]
    public void A_piece_within_the_limit__is_left_whole__and_cjk_sentences_end_without_a_space()
    {
        OversizeSplitter.Split("short text", 5, Samples.Words).Should().Equal("short text");
        OversizeSplitter.Sentences("一二。三四！五").Should().Equal("一二。", "三四！", "五");
        OversizeSplitter.Sentences("3.5 is a number. Yes").Should().Equal("3.5 is a number. ", "Yes");
        FluentActions.Invoking(() => OversizeSplitter.Split("x", 0, Samples.Words)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task A_cut_piece__gives_its_chunks_a_warning()
    {
        var document = Samples.Document(Samples.Paragraph(0, string.Join(' ', Enumerable.Repeat("word", 100))), Samples.Paragraph(1, string.Join(' ', Enumerable.Repeat("other", 25))));

        var chunks = await Samples.ChunkAsync(new TokenChunker(), document, Samples.Options("""{"chunkSize":64}""", limit: 30));

        chunks.Select(chunk => chunk.TokenCount).Should().Equal(30, 30, 30, 10, 25);
        chunks.Take(4).Should().AllSatisfy(chunk => chunk.Fields["warnings"].Should().BeEquivalentTo(new[] { OversizeSplitter.Warning }));
        chunks[^1].Fields.Should().NotContainKey("warnings");
    }
}
