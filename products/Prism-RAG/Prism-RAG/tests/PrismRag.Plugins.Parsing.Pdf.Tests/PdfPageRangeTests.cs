namespace PrismRag.Plugins.Parsing.Pdf.Tests;

[Trait("Category", "Unit")]
public sealed class PdfPageRangeTests
{
    [Fact]
    public void A_single_page__is_a_range_of_one()
    {
        var range = PdfPageRange.Parse("3");

        range.Ranges.Should().Equal((3, (int?)3));
        range.Contains(3).Should().BeTrue();
        range.Contains(2).Should().BeFalse();
        range.Contains(4).Should().BeFalse();
        range.ToString().Should().Be("3");
    }

    [Fact]
    public void Ranges_and_an_open_ended_range__select_their_pages()
    {
        var range = PdfPageRange.Parse(" 1-3 , 8,10- ");

        range.Pages(12).Should().Equal(1, 2, 3, 8, 10, 11, 12);
        range.Pages(9).Should().Equal(1, 2, 3, 8);
        range.ToString().Should().Be("1-3,8,10-");
        PdfPageRange.All.Pages(3).Should().Equal(1, 2, 3);
        PdfPageRange.All.Pages(0).Should().BeEmpty();
    }

    [Theory]
    [InlineData("1-4,3-6,7", "1-7")]
    [InlineData("5-,2-3,8", "2-3,5-")]
    [InlineData("4,1-2,2", "1-2,4")]
    [InlineData("3-5,1-", "1-")]
    [InlineData("1-2,4-5", "1-2,4-5")]
    public void Overlapping_and_adjacent_ranges__are_merged_in_order(string text, string normalised) =>
        PdfPageRange.Parse(text).ToString().Should().Be(normalised);

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("a")]
    [InlineData("-4")]
    [InlineData("5-3")]
    [InlineData("1,,2")]
    [InlineData("1-x")]
    [InlineData("+2")]
    public void Invalid_input__is_rejected_with_a_reason(string text)
    {
        PdfPageRange.TryParse(text, out var range, out var error).Should().BeFalse();
        range.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
        FluentActions.Invoking(() => PdfPageRange.Parse(text)).Should().Throw<FormatException>().WithMessage(error);
    }
}
