using Prism.Studio.Design.Designs;

namespace Prism.Studio.Design.Tests;

/// <summary>Slugs (T5.6; L04, section 2): lower case words joined by single hyphens, starting with a letter, within their length.</summary>
public sealed class SlugTests
{
    [Theory]
    [InlineData("support", true)]
    [InlineData("customer-care-2027", true)]
    [InlineData("a", true)]
    [InlineData("a1-b2", true)]
    [InlineData("", false)]
    [InlineData("Support", false)]
    [InlineData("1support", false)]
    [InlineData("support-", false)]
    [InlineData("-support", false)]
    [InlineData("double--hyphen", false)]
    [InlineData("under_score", false)]
    [InlineData("spa ce", false)]
    [InlineData(null, false)]
    public void A_slug_is_lower_case_words_joined_by_single_hyphens(string? slug, bool valid)
    {
        Slugs.IsValid(slug, Slugs.Design).Should().Be(valid);
    }

    [Fact]
    public void A_solution_slug_has_at_most_24_characters_and_a_design_slug_36()
    {
        Slugs.IsValid(new string('a', 24), Slugs.Solution).Should().BeTrue();
        Slugs.IsValid(new string('a', 25), Slugs.Solution).Should().BeFalse();
        Slugs.IsValid(new string('a', 36), Slugs.Design).Should().BeTrue();
        Slugs.IsValid(new string('a', 37), Slugs.Design).Should().BeFalse();
    }

    [Theory]
    [InlineData("Customer Care 2027!", 24, "customer-care-2027")]
    [InlineData("  Ünïcode -- names ", 24, "n-code-names")]
    [InlineData("2027 plan", 24, "plan")]
    [InlineData("!!!", 24, "design")]
    [InlineData("a very long name that goes on and on", 24, "a-very-long-name-that-go")]
    [InlineData("word-word-word-word-word-word", 24, "word-word-word-word-word")]
    public void A_slug_is_made_from_a_name(string name, int length, string slug)
    {
        Slugs.From(name, length).Should().Be(slug);
        Slugs.IsValid(Slugs.From(name, length), length).Should().BeTrue();
    }
}
