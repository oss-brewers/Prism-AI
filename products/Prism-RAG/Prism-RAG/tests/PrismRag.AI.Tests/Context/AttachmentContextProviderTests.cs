using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Context;

namespace PrismRag.AI.Tests.Context;

[Trait("Category", "Unit")]
public sealed class AttachmentContextProviderTests
{
    // A word is a token, as the budgets below count.
    private static int Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    [Fact]
    public void Attached_text__is_supplied_under_its_name__within_the_budget()
    {
        var texts = new[] { new AttachedText("leave.pdf", "Staff have twenty-five days of leave."), new AttachedText("travel.txt", "Book travel through the portal.") };

        var whole = AttachmentContextProvider.Fit(texts, 100, Words)!;
        var cut = AttachmentContextProvider.Fit(texts, 25, Words)!;

        whole.Should().StartWith(AttachmentContextProvider.Heading).And.Contain("## leave.pdf").And.Contain("twenty-five days").And.Contain("## travel.txt").And.Contain("portal");
        Words(cut).Should().BeLessThanOrEqualTo(25);
        cut.Should().Contain("## leave.pdf").And.NotContain("travel.txt");
        AttachmentContextProvider.Fit(texts, 0, Words).Should().BeNull();
        AttachmentContextProvider.Fit([], 100, Words).Should().BeNull();
        AttachmentContextProvider.Fit(texts, Words(AttachmentContextProvider.Heading) + 1, Words).Should().BeNull("not even a file's name fits");
    }

    [Fact]
    public void A_text_too_long_for_the_budget__is_cut__and_says_so()
    {
        var longText = string.Join(' ', Enumerable.Range(0, 500).Select(index => $"word{index}"));

        var cut = AttachmentContextProvider.Fit([new AttachedText("long.txt", longText)], 60, Words)!;

        Words(cut).Should().BeLessThanOrEqualTo(61);
        cut.Should().Contain("word0").And.NotContain("word499").And.EndWith("[…]");
    }

    [Fact]
    public void The_provider__puts_the_text_in_the_instructions__or_nothing_when_there_is_none()
    {
        var provider = new AttachmentContextProvider([new AttachedText("notes.md", "The code word is heron.")], 100, Words);
        var empty = new AttachmentContextProvider([], 100, Words);

        provider.Text.Should().Contain("heron");
        empty.Text.Should().BeNull();
    }

    [Fact]
    public void An_image__goes_to_a_vision_model_as_image_content__and_is_refused_by_another()
    {
        var images = new[] { new AttachedImage("chart.png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }) };

        var seen = AttachmentContextProvider.Images(images, ModelCapabilities.Chat | ModelCapabilities.Vision);
        var refused = AttachmentContextProvider.Images(images, ModelCapabilities.Chat);
        var none = AttachmentContextProvider.Images([], ModelCapabilities.Chat);

        seen.IsSuccess.Should().BeTrue();
        var content = seen.Value.Should().ContainSingle().Which.Should().BeOfType<DataContent>().Which;
        content.MediaType.Should().Be("image/png");
        content.Name.Should().Be("chart.png");
        refused.IsFailure.Should().BeTrue();
        refused.Error.Code.Should().Be(AttachmentContextProvider.VisionRequiredCode);
        refused.Error.Message.Should().Contain("chart.png").And.Contain("vision");
        none.Value.Should().BeEmpty();
    }
}
