using PrismRag.Api.OpenAICompat;

namespace PrismRag.Api.Tests.OpenAICompat;

/// <summary>The model's <c>[ID:n]</c> markers rewritten as <c>[n]</c> while an answer streams.</summary>
[Trait("Category", "Unit")]
public sealed class MarkerRewriterTests
{
    private static string Rewrite(params string[] chunks)
    {
        var rewriter = new MarkerRewriter();
        return string.Concat(chunks.Select(rewriter.Push)) + rewriter.Flush();
    }

    [Theory]
    [InlineData("Leave is 25 days [ID:1].", "Leave is 25 days [1].")]
    [InlineData("Two [ID:1][ID:12].", "Two [1][12].")]
    [InlineData("No markers.", "No markers.")]
    [InlineData("A [link] and [ID] and [ID:x].", "A [link] and [ID] and [ID:x].")]
    public void Markers__are_rewritten__and_other_brackets_kept(string text, string rewritten) =>
        Rewrite(text).Should().Be(rewritten);

    [Theory]
    [InlineData("Leave [", "ID:1].")]
    [InlineData("Leave [I", "D:1].")]
    [InlineData("Leave [ID", ":1].")]
    [InlineData("Leave [ID:", "1].")]
    [InlineData("Leave [ID:1", "].")]
    public void A_marker_split_over_chunks__is_written_whole(string first, string second) =>
        Rewrite(first, second).Should().Be("Leave [1].");

    [Fact]
    public void The_start_of_a_marker__is_held_back_until_the_next_chunk__and_written_at_the_end()
    {
        var rewriter = new MarkerRewriter();

        rewriter.Push("Leave [ID").Should().Be("Leave ");
        rewriter.Flush().Should().Be("[ID");
        rewriter.Push("[").Should().BeEmpty();
        rewriter.Push("x]").Should().Be("[x]");
        FluentActions.Invoking(() => rewriter.Push(null!)).Should().Throw<ArgumentNullException>();
    }
}
