using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Tests;

/// <summary>
/// The limits of the provider instance and its models: the longest names, the smallest numbers, what an update keeps,
/// the words each refusal gives the form, and how the catalogue fills and overrides what a model says of itself.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ModelsDomainEdgeTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static readonly ModelProviderDescriptor _provider = new()
    {
        Id = "acme",
        DisplayName = "Acme",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "organisation": { "type": "string", "title": "Organisation" },
                "retries": { "type": "integer" },
                "temperature": { "type": "number" },
                "audit": { "type": "boolean" },
                "tier": { "type": "string", "enum": ["free", "paid"] },
                "mode": { "enum": "loose" },
                "label": { "type": 5 }
              }
            }
            """),
        Regions = ["eu", "us"],
    };

    private static readonly ModelProviderDescriptor _local = new()
    {
        Id = "local",
        DisplayName = "Local",
        Capabilities = ModelCapabilities.Chat,
        SettingsSchema = JsonSchemaDocument.Parse("""{ "type": "object" }"""),
    };

    private static ProviderInstance Instance(Uri? baseUrl = null) =>
        ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", baseUrl, "eu", null, _now).Value;

    private static IReadOnlyList<string> Failures(Error error) =>
        [.. ((ValidationError)error).Errors.SelectMany(field => field.Value.Select(message => $"{field.Key}: {message}"))];

    [Fact]
    public void An_update__keeps_the_endpoint_and_region_it_is_not_given__and_takes_those_it_is()
    {
        var instance = Instance(new Uri("https://one.example.com"));

        instance.Update(_provider, null, new Uri("https://two.example.com"), null, null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        (instance.BaseUrl, instance.Region).Should().Be((new Uri("https://two.example.com"), "eu"));
        instance.Update(_provider, null, null, "us", null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        (instance.BaseUrl, instance.Region).Should().Be((new Uri("https://two.example.com"), "us"));
    }

    [Fact]
    public void An_update_with_the_endpoint_and_region_it_has__makes_no_client_out_of_date()
    {
        var instance = Instance(new Uri("https://one.example.com"));

        instance.Update(_provider, null, new Uri("https://one.example.com"), "eu", null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();

        instance.CredentialVersion.Should().Be(1);
        instance.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_provider_and_a_credential_reference__are_required()
    {
        var instance = Instance();

        FluentActions.Invoking(() => ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), null!, "main", null, null, null, _now)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => instance.Update(null!, null, null, null, null, credentialChanged: false, _now)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => instance.UseCredential(string.Empty, "sk-live-0123456789abcd")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => ProviderInstance.Mask(null!)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("abcdefgh1234", "••••1234")]
    [InlineData("abcdefgh123", "••••")]
    public void A_credential_of_twelve_characters_or_more__shows_its_last_four(string credential, string expected) =>
        ProviderInstance.Mask(credential).Should().Be(expected);

    [Fact]
    public void Names_of_the_longest_length__are_taken__and_longer_ones_refused_with_a_reason()
    {
        var longest = new string('n', ProviderInstance.MaximumNameLength);
        var instance = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, longest, null, null, null, _now);
        var tooLong = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, longest + "n", null, null, null, _now);
        var model = Instance().AddManualModel(new string('m', InstanceModel.MaximumNameLength), ModelCapabilities.Chat, 4096, null, null, _now);
        var modelTooLong = Instance().AddManualModel(new string('m', InstanceModel.MaximumNameLength + 1), ModelCapabilities.Chat, 4096, null, null, _now);

        instance.IsSuccess.Should().BeTrue();
        Failures(tooLong.Error).Should().ContainSingle().Which.Should().Be($"name: Enter a name of 1 to {ProviderInstance.MaximumNameLength} characters, without @.");
        model.IsSuccess.Should().BeTrue();
        Failures(modelTooLong.Error).Should().ContainSingle().Which.Should().Be($"name: Enter the model's name, 1 to {InstanceModel.MaximumNameLength} characters.");
    }

    [Fact]
    public void A_region__is_refused_with_the_regions_there_are__or_because_there_are_none()
    {
        var unknown = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", null, "mars", null, _now);
        var none = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _local, "main", new Uri("file:///models"), "eu", null, _now);

        Failures(unknown.Error).Should().Equal("region: Choose one of eu, us.");
        Failures(none.Error).Should().Equal(
            "region: Local has no regions.",
            "baseUrl: Enter an absolute http or https address.");
    }

    [Fact]
    public void A_manual_model__refuses_a_zero_output_limit_and_a_zero_width__each_with_a_reason()
    {
        var instance = Instance();

        var zeroOutput = instance.AddManualModel("chat", ModelCapabilities.Chat, 4096, 0, null, _now);
        var zeroWidth = instance.AddManualModel("embed", ModelCapabilities.Embedding, 512, null, 0, _now);
        var widthForChat = instance.AddManualModel("chat", ModelCapabilities.Chat, 4096, null, 256, _now);
        var nothing = instance.AddManualModel(" ", ModelCapabilities.None, 0, null, null, _now);

        Failures(zeroOutput.Error).Should().Equal("maxOutputTokens: Enter the most tokens the model writes, more than zero, or none.");
        Failures(zeroWidth.Error).Should().Equal("embeddingDimensions: Enter the width of the vectors for an embedding model, and only for one.");
        Failures(widthForChat.Error).Should().ContainSingle().Which.Should().StartWith("embeddingDimensions: ");
        Failures(nothing.Error).Should().Contain("capabilities: Choose what the model can do.")
            .And.Contain("contextWindow: Enter the most tokens the model reads, more than zero.");
    }

    [Fact]
    public void A_manual_model__replaces_the_override_of_its_name__and_sits_beside_other_manual_models()
    {
        var instance = Instance();
        instance.SetModelEnabled("listed", enabled: false, _now);

        var first = instance.AddManualModel("listed", ModelCapabilities.Chat, 4096, null, null, _now);
        var second = instance.AddManualModel("another", ModelCapabilities.Chat, 4096, null, null, _now);
        var again = instance.AddManualModel("another", ModelCapabilities.Chat, 4096, null, null, _now);
        var missing = instance.RemoveManualModel("nowhere", _now);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        instance.Models.Select(model => (model.ModelName, model.IsManual)).Should().BeEquivalentTo([("listed", true), ("another", true)]);
        again.Error.Message.Should().Be("The instance already has a model named another that was added by hand.");
        missing.Error.Message.Should().Be("The instance has no model named nowhere that was added by hand.");
    }

    [Fact]
    public void A_setting__is_refused_in_words_that_name_it_and_what_it_must_be()
    {
        var created = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", null, null,
            new Dictionary<string, string> { ["retries"] = "three", ["temperature"] = "warm", ["audit"] = "yes", ["tier"] = "gold" }, _now);

        Failures(created.Error).Should().BeEquivalentTo(
        [
            "settings.retries: retries must be a whole number.",
            "settings.temperature: temperature must be a number.",
            "settings.audit: audit must be true or false.",
            "settings.tier: tier must be one of free, paid.",
        ]);
    }

    [Fact]
    public void A_setting_whose_enumeration_is_no_list_or_whose_type_is_no_name__takes_any_text()
    {
        var created = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", null, null,
            new Dictionary<string, string> { ["mode"] = "strict", ["label"] = "anything", ["audit"] = "true", ["retries"] = "3", ["temperature"] = "0.5", ["tier"] = "paid" }, _now);

        created.IsSuccess.Should().BeTrue();
        created.Value.SettingValues.Should().Contain("mode", "strict");
    }

    [Fact]
    public void A_default__is_refused_in_words_that_name_the_model_and_what_it_lacks()
    {
        var disabled = new EffectiveModel(new ModelDescriptor("quiet", ModelCapabilities.Chat), false, ModelSource.Discovered, Stale: false);
        var unable = new EffectiveModel(new ModelDescriptor("plain", ModelCapabilities.Chat), true, ModelSource.Discovered, Stale: false);

        DefaultCapabilities.CanBeDefault("chat", disabled).Error.Message.Should().Be("quiet is disabled; enable it before making it a default.");
        DefaultCapabilities.CanBeDefault("vision", unable).Error.Message.Should().Be("plain cannot do vision.");
        DefaultCapabilities.CanBeDefault("chat", null).Error.Message.Should().Be("The instance offers no model of that name.");
        DefaultCapabilities.CanBeDefault("telepathy", unable).Error.Message.Should()
            .Be("telepathy has no default model. The capabilities with a default are: chat, embedding, rerank, vision, speech-to-text, text-to-speech, document-ocr.");
    }

    [Fact]
    public void The_catalogue__keeps_what_the_listing_says__and_fills_only_what_it_leaves_out()
    {
        IReadOnlyList<ModelDescriptor> discovered = [new("embed", ModelCapabilities.Embedding, EmbeddingDimensions: 128), new("bare", ModelCapabilities.Embedding)];
        IReadOnlyList<ModelDescriptor> presets = [new("embed", ModelCapabilities.Embedding, EmbeddingDimensions: 64), new("bare", ModelCapabilities.Embedding, EmbeddingDimensions: 32)];

        var merged = ModelCatalogMerger.Merge(discovered, presets, []);

        merged.Select(model => (model.Descriptor.Name, model.Descriptor.EmbeddingDimensions)).Should().Equal(("bare", 32), ("embed", 128));
    }

    [Fact]
    public void An_override__changes_only_what_it_sets()
    {
        var workspace = WorkspaceId.New(IdFactory.System);
        var instance = IdFactory.System.NewGuid();
        var widthOnly = InstanceModel.Override(instance, workspace, "embed");
        widthOnly.Dimensions = 256;
        var nothingSet = InstanceModel.Override(instance, workspace, "chat");
        IReadOnlyList<ModelDescriptor> discovered =
        [
            new("chat", ModelCapabilities.Chat, ContextWindow: 8192, MaxOutputTokens: 512, TokenizerId: "o200k"),
            new("embed", ModelCapabilities.Embedding, ContextWindow: 512, MaxOutputTokens: 1, EmbeddingDimensions: 64, TokenizerId: "cl100k"),
        ];

        var merged = ModelCatalogMerger.Merge(discovered, [], [widthOnly, nothingSet]);

        merged[0].Descriptor.Should().Be(discovered[0]);
        merged[1].Descriptor.Should().Be(discovered[1] with { EmbeddingDimensions = 256 });
    }
}
