using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Kernel.Tests.Ids;

public class StronglyTypedIdTests
{
    private const string Digits = "0193e1c2a4b57c3d8e9f0a1b2c3d4e5f";

    [Fact]
    public void New__at_increasing_times__produces_ids_that_sort_in_creation_order()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var factory = new IdFactory(time);

        var ids = new List<AgentId>();
        for (var i = 0; i < 20; i++)
        {
            ids.Add(AgentId.New(factory));
            time.Advance(TimeSpan.FromMilliseconds(5));
        }

        ids.Select(id => id.ToString()).Should().BeInAscendingOrder(StringComparer.Ordinal);
        ids.Select(id => id.Value).Should().BeInAscendingOrder();
        ids.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void New__with_a_factory__carries_the_time_of_that_factory_for_every_id_type()
    {
        var factory = new IdFactory(new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero)));
        var expected = factory.NewGuid().ToString("N")[..12];

        UserId.New(factory).Value.ToString("N").Should().StartWith(expected);
        UserId.New(factory).Value.ToString("N").Should().StartWith(expected);
        AgentId.New(factory).Value.ToString("N").Should().StartWith(expected);
        ConversationId.New(factory).Value.ToString("N").Should().StartWith(expected);
        AssistantId.New(factory).Value.ToString("N").Should().StartWith(expected);
        AssistantId.New(factory).Value.ToString("N").Should().StartWith(expected);
        ConversationId.New(factory).Value.ToString("N").Should().StartWith(expected);
    }

    [Fact]
    public void New__without_a_factory__uses_the_system_clock_and_is_never_empty()
    {
        var id = AssistantId.New();

        id.IsEmpty.Should().BeFalse();
        id.Value.Version.Should().Be(7);
    }

    [Fact]
    public void ToString__is_the_prefix_an_underscore_and_32_lower_case_hex_digits()
    {
        var id = AgentId.FromGuid(Guid.ParseExact(Digits, "N"));

        id.ToString().Should().Be($"agt_{Digits}");
    }

    [Fact]
    public void Each_id_type__has_its_own_prefix()
    {
        var value = Guid.ParseExact(Digits, "N");

        UserId.FromGuid(value).ToString().Should().StartWith("usr_");
        UserId.FromGuid(value).ToString().Should().StartWith("usr_");
        AgentId.FromGuid(value).ToString().Should().StartWith("agt_");
        ConversationId.FromGuid(value).ToString().Should().StartWith("conv_");
        AssistantId.FromGuid(value).ToString().Should().StartWith("ast_");
        AssistantId.FromGuid(value).ToString().Should().StartWith("ast_");
        ConversationId.FromGuid(value).ToString().Should().StartWith("conv_");
    }

    [Fact]
    public void Parse__of_the_text_form__round_trips()
    {
        var workspace = UserId.New();
        var user = UserId.New();
        var dataset = AgentId.New();
        var document = ConversationId.New();
        var run = AssistantId.New();
        var assistant = AssistantId.New();
        var conversation = ConversationId.New();

        UserId.Parse(workspace.ToString()).Should().Be(workspace);
        UserId.Parse(user.ToString()).Should().Be(user);
        AgentId.Parse(dataset.ToString()).Should().Be(dataset);
        ConversationId.Parse(document.ToString()).Should().Be(document);
        AssistantId.Parse(run.ToString()).Should().Be(run);
        AssistantId.Parse(assistant.ToString()).Should().Be(assistant);
        ConversationId.Parse(conversation.ToString()).Should().Be(conversation);

        UserId.TryParse(workspace.ToString(), out var parsedWorkspace).Should().BeTrue();
        UserId.TryParse(user.ToString(), out var parsedUser).Should().BeTrue();
        ConversationId.TryParse(document.ToString(), out var parsedDocument).Should().BeTrue();
        AssistantId.TryParse(run.ToString(), out var parsedRun).Should().BeTrue();
        AssistantId.TryParse(assistant.ToString(), out var parsedAssistant).Should().BeTrue();
        parsedAssistant.Should().Be(assistant);
        ConversationId.TryParse(conversation.ToString(), out var parsedConversation).Should().BeTrue();
        parsedConversation.Should().Be(conversation);
        (parsedWorkspace, parsedUser, parsedDocument, parsedRun).Should().Be((workspace, user, document, run));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0193e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("conv_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("dsx0193e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("agt_0193E1C2A4B57C3D8E9F0A1B2C3D4E5F")]
    [InlineData("agt_0193e1c2a4b57c3d8e9f0a1b2c3d4e5")]
    [InlineData("agt_0193e1c2a4b57c3d8e9f0a1b2c3d4e5fa")]
    [InlineData("agt_0193e1c2-a4b5-7c3d-8e9f-0a1b2c3d4e5f")]
    [InlineData("agt_zz93e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("agt_00000000000000000000000000000000")]
    public void TryParse__of_anything_but_the_canonical_form__fails(string? text)
    {
        AgentId.TryParse(text, out var id).Should().BeFalse();
        id.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Parse__of_invalid_text__throws_and_says_what_was_expected()
    {
        var act = () => AgentId.Parse("conv_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f");

        act.Should().Throw<FormatException>().WithMessage("*AgentId*agt_*");
    }

    [Fact]
    public void Default__identifies_nothing_and_does_not_parse()
    {
        AgentId none = default;

        none.IsEmpty.Should().BeTrue();
        AgentId.TryParse(none.ToString(), out _).Should().BeFalse();
        default(UserId).IsEmpty.Should().BeTrue();
        default(UserId).IsEmpty.Should().BeTrue();
        default(ConversationId).IsEmpty.Should().BeTrue();
        default(AssistantId).IsEmpty.Should().BeTrue();
        AssistantId.New().IsEmpty.Should().BeFalse();
        default(ConversationId).IsEmpty.Should().BeTrue();
        ConversationId.New().IsEmpty.Should().BeFalse();
        default(AssistantId).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Json__round_trips_as_a_string_value_and_as_a_dictionary_key()
    {
        var id = AgentId.New();
        var payload = new Dictionary<AgentId, ConversationId> { [id] = ConversationId.New() };

        var json = JsonSerializer.Serialize(payload);
        var read = JsonSerializer.Deserialize<Dictionary<AgentId, ConversationId>>(json);

        json.Should().Contain($"\"{id}\":\"conv_");
        read.Should().Equal(payload);
        JsonSerializer.Serialize(id).Should().Be($"\"{id}\"");
        JsonSerializer.Deserialize<AgentId>($"\"{id}\"").Should().Be(id);
    }

    [Theory]
    [InlineData("\"conv_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f\"")]
    [InlineData("\"nonsense\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void Json__of_anything_but_a_valid_id__fails_clearly(string json)
    {
        var act = () => JsonSerializer.Deserialize<AgentId>(json);

        act.Should().Throw<JsonException>().WithMessage("*AgentId*");
    }

    [Fact]
    public void Json__dictionary_key_that_is_not_a_valid_id__fails_clearly()
    {
        var act = () => JsonSerializer.Deserialize<Dictionary<AgentId, int>>("{\"nonsense\":1}");

        act.Should().Throw<JsonException>();
    }
}
