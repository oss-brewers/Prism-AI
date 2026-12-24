namespace PrismRag.Conformance.Tests;

/// <summary>The comparison of a parsed document with its golden one.</summary>
[Trait("Category", "Unit")]
public sealed class ParsedDocumentGoldenTests
{
    [Fact]
    public void Edges_match_within_the_tolerance__and_any_other_difference_is_named_by_its_path()
    {
        const string golden = """{"blocks":[{"text":"a","position":{"left":1.0,"top":2.0,"right":285.64,"bottom":9.0}}]}""";

        ParsedDocumentGolden.Difference("""{"blocks":[{"text":"a","position":{"left":1.0,"top":2.0,"right":285.63,"bottom":9.0}}]}""", golden).Should().BeNull();
        ParsedDocumentGolden.Difference("""{"blocks":[{"text":"a","position":{"left":1.0,"top":2.0,"right":286.0,"bottom":9.0}}]}""", golden).Should().Be("$.blocks[0].position.right is 286, not 285.64");
        ParsedDocumentGolden.Difference("""{"blocks":[{"text":"b","position":{"left":1.0,"top":2.0,"right":285.64,"bottom":9.0}}]}""", golden).Should().Be("$.blocks[0].text is \"b\", not \"a\"");
        ParsedDocumentGolden.Difference("""{"blocks":[]}""", golden).Should().Be("$.blocks has 0 items, not 1");
        ParsedDocumentGolden.Difference("""{"blocks":[],"extra":1}""", """{"blocks":[]}""").Should().Be("$.extra is extra");
        ParsedDocumentGolden.Difference("""{}""", """{"blocks":[]}""").Should().Be("$.blocks is missing");
        ParsedDocumentGolden.Difference("""{"left":"x"}""", """{"left":"x"}""").Should().BeNull();
    }
}
