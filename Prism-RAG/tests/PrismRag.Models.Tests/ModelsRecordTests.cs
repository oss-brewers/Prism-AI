using PrismRag.Abstractions.Operations;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Usage;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Tests;

/// <summary>The rows the usage store writes (FR-ADM-006): every kind and outcome by its wire name, and the call's figures as recorded.</summary>
[Trait("Category", "Unit")]
public sealed class UsageEventRowTests
{
    [Theory]
    [InlineData(UsageKind.Chat, "chat")]
    [InlineData(UsageKind.Embedding, "embedding")]
    [InlineData(UsageKind.Rerank, "rerank")]
    [InlineData(UsageKind.SpeechToText, "speech-to-text")]
    [InlineData(UsageKind.TextToSpeech, "text-to-speech")]
    [InlineData(UsageKind.DocumentOcr, "document-ocr")]
    [InlineData(UsageKind.WebSearch, "web-search")]
    [InlineData(UsageKind.DocumentUpload, UsageKinds.DocumentUpload)]
    [InlineData(UsageKind.DocumentPages, UsageKinds.DocumentPages)]
    [InlineData(UsageKind.Sandbox, "sandbox")]
    public void From__names_every_kind_by_its_wire_name(UsageKind kind, string expected) =>
        UsageEventRow.From(Record(kind, UsageOutcome.Succeeded)).Kind.Should().Be(expected);

    [Theory]
    [InlineData(UsageOutcome.Succeeded, "succeeded")]
    [InlineData(UsageOutcome.Cancelled, "cancelled")]
    [InlineData(UsageOutcome.FailedOver, "failover")]
    [InlineData(UsageOutcome.Failed, "failed")]
    public void From__names_every_outcome_by_its_wire_name(UsageOutcome outcome, string expected) =>
        UsageEventRow.From(Record(UsageKind.Chat, outcome)).Outcome.Should().Be(expected);

    [Fact]
    public void From__keeps_the_call_s_figures_and_who_made_it()
    {
        var user = UserId.New();
        var record = Record(UsageKind.Chat, UsageOutcome.Succeeded) with { User = user, Resource = "assistant-1", InputTokens = 10, OutputTokens = 20, CachedInputTokens = 3, ReasoningTokens = 4, Units = 1.5, Duration = TimeSpan.FromMilliseconds(1234.9) };

        var row = UsageEventRow.From(record);

        row.Should().BeEquivalentTo(new
        {
            UserId = (Guid?)user.Value,
            Feature = "chat",
            ResourceId = "assistant-1",
            Provider = "scripted",
            Instance = "main",
            Model = "scripted-chat",
            InputTokens = 10L,
            OutputTokens = 20L,
            CachedTokens = 3L,
            ReasoningTokens = 4L,
            Units = 1.5,
            DurationMs = 1234L,
        });
    }

    private static UsageRecord Record(UsageKind kind, UsageOutcome outcome) => new()
    {
        Workspace = WorkspaceId.New(),
        Kind = kind,
        Provider = "scripted",
        Instance = "main",
        Model = "scripted-chat",
        OccurredAt = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
        Source = "chat",
        Outcome = outcome,
    };
}

/// <summary>The members of a model group (FR-MOD-013): a member that is no reference, a full group, and a position outside the list are refused.</summary>
[Trait("Category", "Unit")]
public sealed class ModelGroupMemberTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AddMember__refuses_what_is_no_model_reference__and_a_position_outside_the_list()
    {
        var group = Group("a@main@scripted");

        var notAReference = group.AddMember("not a reference", null, _now);
        var negative = group.AddMember("b@main@scripted", -1, _now);
        var beyond = group.AddMember("b@main@scripted", 2, _now);
        var first = group.AddMember("b@main@scripted", 0, _now);

        notAReference.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        negative.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        beyond.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        first.IsSuccess.Should().BeTrue();
        group.Members.Select(member => member.ToString()).Should().Equal("b@main@scripted", "a@main@scripted");
    }

    [Fact]
    public void AddMember__to_a_full_group__is_refused()
    {
        var group = Group([.. Enumerable.Range(0, ModelGroup.MaximumMembers).Select(index => $"m{index}@main@scripted")]);

        var added = group.AddMember("one-more@main@scripted", null, _now);

        added.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        group.Members.Should().HaveCount(ModelGroup.MaximumMembers);
    }

    [Fact]
    public void Update__keeps_what_is_not_given__and_clears_a_blank_description()
    {
        var created = ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), "support", "Support chats.", ["a@main@scripted"], _now).Value;

        created.Update(null, null, null, _now).IsSuccess.Should().BeTrue();
        var kept = created.Description;
        created.Update(null, "   ", null, _now).IsSuccess.Should().BeTrue();

        kept.Should().Be("Support chats.");
        created.Description.Should().BeNull();
        created.Name.Should().Be("support");
    }

    private static ModelGroup Group(params string[] members) =>
        ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), "support", null, members, _now).Value;
}
