using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.SharedKernel.Tests.Ids;

public class StronglyTypedIdTests
{
    private const string Digits = "0193e1c2a4b57c3d8e9f0a1b2c3d4e5f";

    [Fact]
    public void New__at_increasing_times__produces_ids_that_sort_in_creation_order()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var factory = new IdFactory(time);

        var ids = new List<DatasetId>();
        for (var i = 0; i < 20; i++)
        {
            ids.Add(DatasetId.New(factory));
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

        WorkspaceId.New(factory).Value.ToString("N").Should().StartWith(expected);
        UserId.New(factory).Value.ToString("N").Should().StartWith(expected);
        DatasetId.New(factory).Value.ToString("N").Should().StartWith(expected);
        DocumentId.New(factory).Value.ToString("N").Should().StartWith(expected);
        RunId.New(factory).Value.ToString("N").Should().StartWith(expected);
        AssistantId.New(factory).Value.ToString("N").Should().StartWith(expected);
        ConversationId.New(factory).Value.ToString("N").Should().StartWith(expected);
    }

    [Fact]
    public void New__without_a_factory__uses_the_system_clock_and_is_never_empty()
    {
        var id = RunId.New();

        id.IsEmpty.Should().BeFalse();
        id.Value.Version.Should().Be(7);
    }

    [Fact]
    public void ToString__is_the_prefix_an_underscore_and_32_lower_case_hex_digits()
    {
        var id = DatasetId.FromGuid(Guid.ParseExact(Digits, "N"));

        id.ToString().Should().Be($"ds_{Digits}");
    }

    [Fact]
    public void Each_id_type__has_its_own_prefix()
    {
        var value = Guid.ParseExact(Digits, "N");

        WorkspaceId.FromGuid(value).ToString().Should().StartWith("ws_");
        UserId.FromGuid(value).ToString().Should().StartWith("usr_");
        DatasetId.FromGuid(value).ToString().Should().StartWith("ds_");
        DocumentId.FromGuid(value).ToString().Should().StartWith("doc_");
        RunId.FromGuid(value).ToString().Should().StartWith("run_");
        AssistantId.FromGuid(value).ToString().Should().StartWith("ast_");
        ConversationId.FromGuid(value).ToString().Should().StartWith("conv_");
    }

    [Fact]
    public void Parse__of_the_text_form__round_trips()
    {
        var workspace = WorkspaceId.New();
        var user = UserId.New();
        var dataset = DatasetId.New();
        var document = DocumentId.New();
        var run = RunId.New();
        var assistant = AssistantId.New();
        var conversation = ConversationId.New();

        WorkspaceId.Parse(workspace.ToString()).Should().Be(workspace);
        UserId.Parse(user.ToString()).Should().Be(user);
        DatasetId.Parse(dataset.ToString()).Should().Be(dataset);
        DocumentId.Parse(document.ToString()).Should().Be(document);
        RunId.Parse(run.ToString()).Should().Be(run);
        AssistantId.Parse(assistant.ToString()).Should().Be(assistant);
        ConversationId.Parse(conversation.ToString()).Should().Be(conversation);

        WorkspaceId.TryParse(workspace.ToString(), out var parsedWorkspace).Should().BeTrue();
        UserId.TryParse(user.ToString(), out var parsedUser).Should().BeTrue();
        DocumentId.TryParse(document.ToString(), out var parsedDocument).Should().BeTrue();
        RunId.TryParse(run.ToString(), out var parsedRun).Should().BeTrue();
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
    [InlineData("doc_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("dsx0193e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("ds_0193E1C2A4B57C3D8E9F0A1B2C3D4E5F")]
    [InlineData("ds_0193e1c2a4b57c3d8e9f0a1b2c3d4e5")]
    [InlineData("ds_0193e1c2a4b57c3d8e9f0a1b2c3d4e5fa")]
    [InlineData("ds_0193e1c2-a4b5-7c3d-8e9f-0a1b2c3d4e5f")]
    [InlineData("ds_zz93e1c2a4b57c3d8e9f0a1b2c3d4e5f")]
    [InlineData("ds_00000000000000000000000000000000")]
    public void TryParse__of_anything_but_the_canonical_form__fails(string? text)
    {
        DatasetId.TryParse(text, out var id).Should().BeFalse();
        id.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Parse__of_invalid_text__throws_and_says_what_was_expected()
    {
        var act = () => DatasetId.Parse("doc_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f");

        act.Should().Throw<FormatException>().WithMessage("*DatasetId*ds_*");
    }

    [Fact]
    public void Default__identifies_nothing_and_does_not_parse()
    {
        DatasetId none = default;

        none.IsEmpty.Should().BeTrue();
        DatasetId.TryParse(none.ToString(), out _).Should().BeFalse();
        default(WorkspaceId).IsEmpty.Should().BeTrue();
        default(UserId).IsEmpty.Should().BeTrue();
        default(DocumentId).IsEmpty.Should().BeTrue();
        default(AssistantId).IsEmpty.Should().BeTrue();
        AssistantId.New().IsEmpty.Should().BeFalse();
        default(ConversationId).IsEmpty.Should().BeTrue();
        ConversationId.New().IsEmpty.Should().BeFalse();
        default(RunId).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Json__round_trips_as_a_string_value_and_as_a_dictionary_key()
    {
        var id = DatasetId.New();
        var payload = new Dictionary<DatasetId, DocumentId> { [id] = DocumentId.New() };

        var json = JsonSerializer.Serialize(payload);
        var read = JsonSerializer.Deserialize<Dictionary<DatasetId, DocumentId>>(json);

        json.Should().Contain($"\"{id}\":\"doc_");
        read.Should().Equal(payload);
        JsonSerializer.Serialize(id).Should().Be($"\"{id}\"");
        JsonSerializer.Deserialize<DatasetId>($"\"{id}\"").Should().Be(id);
    }

    [Theory]
    [InlineData("\"doc_0193e1c2a4b57c3d8e9f0a1b2c3d4e5f\"")]
    [InlineData("\"nonsense\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void Json__of_anything_but_a_valid_id__fails_clearly(string json)
    {
        var act = () => JsonSerializer.Deserialize<DatasetId>(json);

        act.Should().Throw<JsonException>().WithMessage("*DatasetId*");
    }

    [Fact]
    public void Json__dictionary_key_that_is_not_a_valid_id__fails_clearly()
    {
        var act = () => JsonSerializer.Deserialize<Dictionary<DatasetId, int>>("{\"nonsense\":1}");

        act.Should().Throw<JsonException>();
    }
}
