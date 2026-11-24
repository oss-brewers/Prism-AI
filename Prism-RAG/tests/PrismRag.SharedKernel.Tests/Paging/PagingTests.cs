using PrismRag.SharedKernel.Paging;

namespace PrismRag.SharedKernel.Tests.Paging;

public class PagingTests
{
    [Fact]
    public void PageRequest__without_values__is_the_first_page_at_the_default_size()
    {
        var request = PageRequest.Create().Value;

        request.Limit.Should().Be(PageRequest.DefaultLimit);
        request.Cursor.Should().BeNull();
        default(PageRequest).Limit.Should().Be(PageRequest.DefaultLimit);
        default(PageRequest).Cursor.Should().BeNull();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(200)]
    public void PageRequest__with_a_limit_in_range__keeps_it(int limit)
    {
        PageRequest.Create(limit, "token").Value.Should().Match<PageRequest>(request => request.Limit == limit && request.Cursor == "token");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(201)]
    public void PageRequest__with_a_limit_out_of_range__is_a_validation_failure(int limit)
    {
        PageRequest.Create(limit).Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("limit");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PageRequest__with_a_blank_cursor__means_the_first_page(string cursor)
    {
        PageRequest.Create(10, cursor).Value.Cursor.Should().BeNull();
    }

    [Fact]
    public void Page__knows_whether_another_page_follows()
    {
        new Page<int>([1, 2], "next").HasMore.Should().BeTrue();
        new Page<int>([1, 2]).HasMore.Should().BeFalse();
    }

    [Fact]
    public void Page__Map__transforms_the_items_and_keeps_the_cursor_and_total()
    {
        var page = new Page<int>([1, 2, 3], "next", 42);

        var mapped = page.Map(value => $"#{value}");

        mapped.Items.Should().Equal("#1", "#2", "#3");
        mapped.NextCursor.Should().Be("next");
        mapped.Total.Should().Be(42);
        FluentActions.Invoking(() => page.Map<string>(null!)).Should().Throw<ArgumentNullException>();
    }
}
