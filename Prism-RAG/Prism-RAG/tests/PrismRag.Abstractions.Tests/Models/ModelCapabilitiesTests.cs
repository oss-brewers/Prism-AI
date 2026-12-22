using PrismRag.Abstractions.Models;

namespace PrismRag.Abstractions.Tests.Models;

public sealed class ModelCapabilitiesTests
{
    [Fact]
    public void Flags__combine_and_each_is_its_own_bit()
    {
        var chat = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools;
        var values = Enum.GetValues<ModelCapabilities>().Where(value => value != ModelCapabilities.None).ToArray();

        chat.HasFlag(ModelCapabilities.Tools).Should().BeTrue();
        chat.HasFlag(ModelCapabilities.Vision).Should().BeFalse();
        values.Should().HaveCount(11);
        values.Select(value => (int)value).Should().OnlyContain(value => int.IsPow2(value));
    }

    [Fact]
    public void Supports__is_true_only_when_every_required_capability_is_present()
    {
        var model = ModelCapabilities.Chat | ModelCapabilities.Vision;

        model.Supports(ModelCapabilities.Chat).Should().BeTrue();
        model.Supports(ModelCapabilities.Chat | ModelCapabilities.Vision).Should().BeTrue();
        model.Supports(ModelCapabilities.Chat | ModelCapabilities.Tools).Should().BeFalse();
        model.Supports(ModelCapabilities.None).Should().BeTrue();
    }

    [Fact]
    public void ToNames__lists_the_set_capabilities_in_a_fixed_order()
    {
        var names = (ModelCapabilities.StructuredOutput | ModelCapabilities.Chat | ModelCapabilities.SpeechToText).ToNames();

        names.Should().Equal("chat", "structured-output", "speech-to-text");
        ModelCapabilities.None.ToNames().Should().BeEmpty();
    }

    [Theory]
    [InlineData("chat", ModelCapabilities.Chat)]
    [InlineData("chat,tools", ModelCapabilities.Chat | ModelCapabilities.Tools)]
    [InlineData("Chat | Streaming", ModelCapabilities.Chat | ModelCapabilities.Streaming)]
    [InlineData("structured-output; StructuredOutput structured_output", ModelCapabilities.StructuredOutput)]
    [InlineData("EMBEDDING", ModelCapabilities.Embedding)]
    [InlineData("rerank, text-to-speech, document-ocr", ModelCapabilities.Rerank | ModelCapabilities.TextToSpeech | ModelCapabilities.DocumentOcr)]
    [InlineData("none", ModelCapabilities.None)]
    [InlineData("None, vision, reasoning", ModelCapabilities.Vision | ModelCapabilities.Reasoning)]
    [InlineData("", ModelCapabilities.None)]
    [InlineData("   ", ModelCapabilities.None)]
    [InlineData(null, ModelCapabilities.None)]
    public void Parse__names_in_any_spelling_and_separation__give_the_flags(string? text, ModelCapabilities expected)
    {
        ModelCapabilitiesExtensions.TryParse(text, out var parsed).Should().BeTrue();
        parsed.Should().Be(expected);
        ModelCapabilitiesExtensions.Parse(text).Should().Be(expected);
    }

    [Fact]
    public void Parse__every_name_that_is_written__is_read_back()
    {
        var all = Enum.GetValues<ModelCapabilities>().Aggregate(ModelCapabilities.None, (sum, value) => sum | value);

        ModelCapabilitiesExtensions.Parse(string.Join(",", all.ToNames())).Should().Be(all);
    }

    [Theory]
    [InlineData("telepathy")]
    [InlineData("chat, telepathy")]
    public void Parse__a_name_that_is_not_a_capability__fails_and_lists_the_names(string text)
    {
        var act = () => ModelCapabilitiesExtensions.Parse(text);

        ModelCapabilitiesExtensions.TryParse(text, out var parsed).Should().BeFalse();
        parsed.Should().Be(ModelCapabilities.None);
        act.Should().Throw<FormatException>().WithMessage("*structured-output*");
    }

    [Fact]
    public void ConnectionCheck__reports_success_or_the_reason_for_failure()
    {
        var noMessage = () => ConnectionCheck.Failure(" ");

        ConnectionCheck.Success(TimeSpan.FromMilliseconds(120)).Should().Be(new ConnectionCheck(true, null, TimeSpan.FromMilliseconds(120)));
        ConnectionCheck.Success().Succeeded.Should().BeTrue();
        ConnectionCheck.Failure("401 Unauthorized").Should().Be(new ConnectionCheck(false, "401 Unauthorized"));
        noMessage.Should().Throw<ArgumentException>();
    }
}
