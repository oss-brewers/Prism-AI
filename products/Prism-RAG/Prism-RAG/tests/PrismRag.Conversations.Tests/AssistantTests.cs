using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Tests;

/// <summary>The assistant and its settings (FR-CHAT-001…005, 020): presets, ranges, variables and retrieval settings.</summary>
[Trait("Category", "Unit")]
public sealed class AssistantTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private static Result<Assistant> Create(AssistantRequest request) =>
        Assistant.Create(AssistantId.New(), WorkspaceId.New(), UserId.New(), request, "scripted-chat@main@scripted", _now);

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Errors(Result<Assistant> result) => ((ValidationError)result.Error).Errors;

    [Theory]
    [InlineData("precise", 0.2, 0.75, 0.5, 0.5)]
    [InlineData("balanced", 0.5, 0.85, 0.2, 0.3)]
    [InlineData("creative", 0.8, 0.9, 0.1, 0.1)]
    [InlineData("Creative", 0.8, 0.9, 0.1, 0.1)]
    public void A_preset__sets_its_documented_values(string preset, double temperature, double topP, double presence, double frequency)
    {
        var generation = Create(new AssistantRequest("Helper") { Preset = preset }).Value.Generation;

        (generation.Temperature, generation.TopP, generation.PresencePenalty, generation.FrequencyPenalty, generation.MaxOutputTokens).Should().Be((temperature, topP, presence, frequency, 4096));
        generation.Preset.Should().Be(string.Equals(preset, "creative", StringComparison.OrdinalIgnoreCase) ? "creative" : preset);
    }

    [Fact]
    public void Without_a_preset__the_assistant_is_precise__and_the_most_output_tokens_goes_with_any_preset()
    {
        var generation = Create(new AssistantRequest("Helper") { MaxOutputTokens = 512 }).Value.Generation;

        generation.Should().Be(new GenerationSettings("precise", 0.2, 0.75, 0.5, 0.5, 512));
    }

    [Fact]
    public void Manual_values__are_kept_within_their_ranges__and_others_are_refused_by_field()
    {
        var manual = Create(new AssistantRequest("Helper") { Preset = "manual", Temperature = 1.2, TopP = 1, PresencePenalty = -2, FrequencyPenalty = 2 });
        var wrong = Create(new AssistantRequest("Helper") { Preset = "manual", Temperature = 2.5, TopP = -0.1, PresencePenalty = 3, FrequencyPenalty = double.NaN, MaxOutputTokens = 0 });
        var unknown = Create(new AssistantRequest("Helper") { Preset = "wild" });
        var mixed = Create(new AssistantRequest("Helper") { Preset = "precise", Temperature = 1 });

        manual.Value.Generation.Should().Be(new GenerationSettings("manual", 1.2, 1, -2, 2, 4096));
        Errors(wrong).Keys.Should().BeEquivalentTo(["temperature", "topP", "presencePenalty", "frequencyPenalty", "maxOutputTokens"]);
        Errors(unknown).Keys.Should().Equal("preset");
        Errors(mixed).Keys.Should().Equal("preset");
    }

    [Fact]
    public void Variable_keys__are_unique__well_formed__and_never_knowledge()
    {
        var ok = Create(new AssistantRequest("Helper") { Variables = [new PromptVariable(" role ", false), new PromptVariable("tone_2", true)] });

        ok.Value.Variables.Should().Equal(new PromptVariable("role", false), new PromptVariable("tone_2", true));
        Errors(Create(new AssistantRequest("Helper") { Variables = [new("role", false), new("Role", true)] }))["variables"].Single().Should().Contain("own");
        Errors(Create(new AssistantRequest("Helper") { Variables = [new("1st", false)] }))["variables"].Single().Should().Contain("letter");
        Errors(Create(new AssistantRequest("Helper") { Variables = [new("knowledge", false)] }))["variables"].Single().Should().Contain("retrieved passages");
        Errors(Create(new AssistantRequest("Helper") { Variables = [.. Enumerable.Range(0, 33).Select(index => new PromptVariable($"v{index}", true))] })).Keys.Should().Equal("variables");
    }

    [Fact]
    public void Retrieval_settings_out_of_range__are_refused_under_retrieval()
    {
        var result = Create(new AssistantRequest("Helper") { Retrieval = new RetrievalSettings { TopN = 100, RerankCandidates = 10 } });

        Errors(result).Keys.Should().Equal("retrieval.topN");
    }

    [Fact]
    public void An_assistant_without_datasets__is_a_plain_model_chat__with_the_default_prompt_and_no_warning()
    {
        var assistant = Create(new AssistantRequest("Plain")).Value;

        assistant.Datasets.Should().BeEmpty();
        assistant.SystemPrompt.Should().Contain("{knowledge}").And.Contain("[ID:");
        assistant.Warnings.Should().BeEmpty();
        assistant.Retrieval.Should().Be(RetrievalSettings.Default);
        assistant.Features.Should().Be(new AssistantFeatures());
    }

    [Fact]
    public void A_prompt_without_knowledge__for_an_assistant_with_datasets__is_allowed_with_a_warning()
    {
        var assistant = Create(new AssistantRequest("Helper") { Datasets = [DatasetId.New(), default], SystemPrompt = "Be brief." });
        var warned = Create(new AssistantRequest("Helper") { Datasets = [DatasetId.New()], SystemPrompt = "Be brief." }).Value;

        Errors(assistant).Keys.Should().Equal("datasets");
        warned.Warnings.Should().ContainSingle().Which.Should().Contain("{knowledge}");
    }

    [Fact]
    public void Names_and_texts__are_checked__trimmed__and_blank_ones_left_out()
    {
        var assistant = Create(new AssistantRequest("  Helper  ") { Description = " ", Greeting = " Hi! ", EmptyResponse = "" }).Value;

        (assistant.Name, assistant.Description, assistant.Greeting, assistant.EmptyResponse).Should().Be(("Helper", null, "Hi!", null));
        Errors(Create(new AssistantRequest(" "))).Keys.Should().Equal("name");
        Errors(Create(new AssistantRequest(new string('x', 129)))).Keys.Should().Equal("name");
        Errors(Create(new AssistantRequest("Helper") { Description = new string('x', 2001), Greeting = new string('x', 20_001) })).Keys.Should().BeEquivalentTo(["description", "greeting"]);
    }

    [Fact]
    public void A_copy_keeps_every_setting_under_its_own_name__and_a_deleted_assistant_stays_deleted()
    {
        var original = Create(new AssistantRequest("Helper") { Preset = "manual", Temperature = 1.1, Greeting = "Hi", Datasets = [DatasetId.New()], Variables = [new("role", false)] }).Value;

        var copy = original.Duplicate(AssistantId.New(), null, _now.AddMinutes(1)).Value;
        var named = original.Duplicate(AssistantId.New(), "Other", _now).Value;
        original.Delete(_now);
        var first = original.DeletedAt;
        original.Delete(_now.AddDays(1));

        copy.Name.Should().Be("Helper (copy)");
        (copy.Generation, copy.Greeting, copy.ChatModel, copy.OwnerUserId, copy.WorkspaceId).Should().Be((original.Generation, original.Greeting, original.ChatModel, original.OwnerUserId, original.WorkspaceId));
        copy.Datasets.Should().Equal(original.Datasets);
        copy.Variables.Should().Equal(original.Variables);
        copy.Id.Should().NotBe(original.Id);
        named.Name.Should().Be("Other");
        original.DeletedAt.Should().Be(first);
    }

    [Fact]
    public void A_missing_name__every_long_text__and_variable_keys_at_their_bounds__are_checked()
    {
        Errors(Create(new AssistantRequest(null!))).Keys.Should().Equal("name");
        Errors(Create(new AssistantRequest("Helper") { SystemPrompt = new string('x', 20_001), EmptyResponse = new string('x', 20_001) })).Keys.Should().BeEquivalentTo(["systemPrompt", "emptyResponse"]);
        Create(new AssistantRequest("Helper") { Variables = [new("_" + new string('a', 63), false), new("A9", true)] }).IsSuccess.Should().BeTrue();
        Errors(Create(new AssistantRequest("Helper") { Variables = [new(new string('a', 65), false)] })).Keys.Should().Equal("variables");
        Errors(Create(new AssistantRequest("Helper") { Variables = [new("bad-key", false)] })).Keys.Should().Equal("variables");
        Errors(Create(new AssistantRequest("Helper") { Variables = [new(null!, false)] })).Keys.Should().Equal("variables");
        Create(new AssistantRequest("Helper") { Datasets = [.. Enumerable.Range(0, 32).Select(_ => DatasetId.New())] }).IsSuccess.Should().BeTrue();
        Errors(Create(new AssistantRequest("Helper") { Datasets = [.. Enumerable.Range(0, 33).Select(_ => DatasetId.New())] })).Keys.Should().Equal("datasets");
        Create(new AssistantRequest("Helper") { Features = new AssistantFeatures(Citations: false) }).Value.Features.Citations.Should().BeFalse();
        Create(new AssistantRequest("Helper") { SystemPrompt = "  Answer {knowledge}  " }).Value.SystemPrompt.Should().Be("Answer {knowledge}");
    }

    [Fact]
    public void A_manual_preset_without_values__takes_the_default_presets__and_a_copy_of_a_manual_assistant_keeps_them()
    {
        var manual = Create(new AssistantRequest("Helper") { Preset = "manual", TopP = 0.5 }).Value;

        manual.Generation.Should().Be(new GenerationSettings("manual", 0.2, 0.5, 0.5, 0.5, 4096));
        manual.ToRequest("Copy").Should().BeEquivalentTo(new { Preset = "manual", Temperature = 0.2, TopP = 0.5, PresencePenalty = 0.5, FrequencyPenalty = 0.5 });
        Create(new AssistantRequest("Helper")).Value.ToRequest("Copy").Temperature.Should().BeNull("a preset's values are its own");
        manual.Duplicate(AssistantId.New(), new string('x', 200), _now).Value.Name.Should().HaveLength(Assistant.MaximumNameLength);
        manual.Duplicate(AssistantId.New(), " ", _now).IsFailure.Should().BeTrue();
        GenerationPresets.Values("manual").Should().BeNull();
        FluentActions.Invoking(() => GenerationPresets.Resolve(null!)).Should().Throw<ArgumentNullException>();
    }
}
