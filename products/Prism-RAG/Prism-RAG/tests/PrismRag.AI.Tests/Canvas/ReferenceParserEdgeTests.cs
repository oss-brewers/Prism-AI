using PrismRag.AI.Canvas;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// The Liquid a reference parser reads (design document 04): whitespace control, numbers and ranges, quoted keys in
/// brackets, operators of two characters, and what it reports as malformed with its position.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReferenceParserEdgeTests
{
    private static IEnumerable<string> Texts(ParsedText parsed) => parsed.References.Select(reference => reference.Text);

    [Fact]
    public void Whitespace_control__is_read_past_on_either_side_of_an_output_and_a_tag()
    {
        var output = ReferenceParser.Parse("{{- kb.content -}}");
        var tag = ReferenceParser.Parse("{%- if conv.tier == \"gold\" -%}Gold{%- endif -%}");

        Texts(output).Should().Equal("kb.content");
        output.Errors.Should().BeEmpty();
        Texts(tag).Should().Equal("conv.tier");
        tag.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Numbers_negative_numbers_and_ranges__are_literals_not_references()
    {
        var parsed = ReferenceParser.Parse("{% for i in (1..sys.count) %}{{ i | plus: -3 | times: 2.5 }}{% endfor %}");

        Texts(parsed).Should().Equal("sys.count");
        parsed.Errors.Should().BeEmpty();
        parsed.Filters.Should().Equal("plus", "times");
    }

    [Fact]
    public void Two_character_operators__and_quoted_keys_in_brackets__are_read_whole()
    {
        var parsed = ReferenceParser.Parse("{% if kb.results[\"top hit\"].score >= 0.5 and sys.turns <= 3 and conv.a != conv.b %}x{% endif %}");

        Texts(parsed).Should().Contain(["sys.turns", "conv.a", "conv.b"]);
        parsed.References.Should().Contain(reference => reference.Root == "kb");
        parsed.Errors.Should().BeEmpty();
    }

    [Fact]
    public void A_bracket_quote_that_is_not_closed__runs_to_the_end_of_the_expression()
    {
        var parsed = ReferenceParser.Parse("{{ kb.results[\"open }}");

        parsed.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("{{ kb.content | append: \"open }}", "is not closed")]
    [InlineData("{{ kb.content ; other }}", "cannot appear")]
    [InlineData("{{ kb.content }", "is not closed with '}}'")]
    [InlineData("{% if kb.content", "is not closed with '%}'")]
    [InlineData("{% raw %}{{ not.read }}", "is not closed with 'endraw'")]
    [InlineData("{{   }}", "hold no reference")]
    public void What_is_malformed__is_reported_with_where_it_is(string text, string message)
    {
        var parsed = ReferenceParser.Parse(text);

        parsed.Errors.Should().Contain(error => error.Message.Contains(message, StringComparison.Ordinal));
        parsed.Errors.Should().OnlyContain(error => error.Position >= 0 && error.Position < text.Length);
    }

    [Fact]
    public void A_raw_block__escapes_its_braces__and_plain_text_is_no_template()
    {
        var raw = ReferenceParser.Parse("{% raw %}{{ not.read }}{% endraw %}{{ kb.content }}");
        var plain = ReferenceParser.Parse("No braces here.");

        Texts(raw).Should().Equal("kb.content");
        raw.Whole.Should().BeNull("a text with a tag is no whole reference");
        plain.Should().BeSameAs(ParsedText.Plain);
        plain.IsTemplate.Should().BeFalse();
    }

    [Fact]
    public void A_text_that_is_one_reference_alone__is_whole__unless_it_is_filtered()
    {
        ReferenceParser.Parse("{{ kb.content }}").Whole!.Text.Should().Be("kb.content");
        ReferenceParser.Parse("{{ kb.content | upcase }}").Whole.Should().BeNull();
        ReferenceParser.Parse("Answer: {{ kb.content }}").Whole.Should().BeNull();
    }
}
