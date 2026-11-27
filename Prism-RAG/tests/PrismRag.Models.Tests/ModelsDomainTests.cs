using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Tests;

[Trait("Category", "Unit")]
public sealed class ModelRefTests
{
    [Theory]
    [InlineData("gpt-4o@main@openai", "gpt-4o", "main", "openai")]
    [InlineData("meta-llama/Llama-3.1-8B@local@ollama", "meta-llama/Llama-3.1-8B", "local", "ollama")]
    [InlineData("acme@v2/model@eu@compat", "acme@v2/model", "eu", "compat")]
    public void Parses_three_parts__splitting_from_the_right(string text, string model, string instance, string provider)
    {
        var reference = ModelRef.Parse(text);

        reference.Should().Be(new ModelRef(model, instance, provider));
        reference.ToString().Should().Be(text, "a reference round-trips");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gpt-4o")]
    [InlineData("gpt-4o@openai")]
    [InlineData("@main@openai")]
    [InlineData("gpt-4o@@openai")]
    [InlineData("gpt-4o@main@")]
    [InlineData("gpt-4o@ main@openai")]
    public void Refuses_what_is_not_a_reference(string? text)
    {
        ModelRef.TryParse(text, out _).Should().BeFalse();
        FluentActions.Invoking(() => ModelRef.Parse(text!)).Should().Throw<FormatException>().WithMessage("*model@instance@provider*");
    }

    [Fact]
    public void A_use__names_its_feature_and_resource() =>
        new ModelUse("ingestion.embed", "ds_1").Should().Be(new ModelUse("ingestion.embed", "ds_1"));
}

[Trait("Category", "Unit")]
public sealed class ProviderInstanceTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly ModelProviderDescriptor _provider = new()
    {
        Id = "acme",
        DisplayName = "Acme",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "required": ["organisation"],
              "properties": {
                "organisation": { "type": "string", "title": "Organisation" },
                "retries": { "type": "integer" },
                "temperature": { "type": "number" },
                "audit": { "type": "boolean" },
                "tier": { "type": "string", "enum": ["free", "paid"] }
              }
            }
            """),
        Regions = ["eu", "us"],
    };

    private static ProviderInstance Instance() =>
        ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", null, "eu", new Dictionary<string, string> { ["organisation"] = "org-1" }, _now).Value;

    [Fact]
    public void Settings__are_checked_against_the_providers_schema()
    {
        var created = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, "main", new Uri("ftp://example.com"), "mars",
            new Dictionary<string, string> { ["retries"] = "three", ["temperature"] = "warm", ["audit"] = "yes", ["tier"] = "gold", ["colour"] = "blue" }, _now);

        created.IsFailure.Should().BeTrue();
        created.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        var fields = ((ValidationError)created.Error).Errors.Select(error => error.Key).ToList();
        fields.Should().BeEquivalentTo("settings.organisation", "settings.retries", "settings.temperature", "settings.audit", "settings.tier", "settings.colour", "region", "baseUrl");
    }

    [Theory]
    [InlineData("")]
    [InlineData("has@at")]
    public void A_name__is_required_and_holds_no_at(string name) =>
        ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _provider, name, null, null, new Dictionary<string, string> { ["organisation"] = "o" }, _now)
            .IsFailure.Should().BeTrue();

    [Fact]
    public void A_credential_or_endpoint_change__raises_the_credential_version()
    {
        var instance = Instance();

        instance.Update(_provider, "renamed", null, null, null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        instance.CredentialVersion.Should().Be(1, "a new name reaches the provider no differently");
        instance.Update(_provider, null, new Uri("https://acme.example.com"), null, null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        instance.Update(_provider, null, null, "us", null, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        instance.Update(_provider, null, null, null, null, credentialChanged: true, _now).IsSuccess.Should().BeTrue();

        instance.CredentialVersion.Should().Be(4);
        instance.Name.Should().Be("renamed");
        instance.Update(_provider, null, null, "mars", new Dictionary<string, string>(), credentialChanged: false, _now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_settings_change__raises_the_credential_version__and_the_same_settings_do_not()
    {
        var instance = Instance();

        instance.Update(_provider, null, null, null, new Dictionary<string, string> { ["organisation"] = "org-1" }, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        instance.CredentialVersion.Should().Be(1, "the settings are as they were");
        instance.Update(_provider, null, null, null, new Dictionary<string, string> { ["organisation"] = "org-2" }, credentialChanged: false, _now).IsSuccess.Should().BeTrue();

        instance.CredentialVersion.Should().Be(2, "a client is made from the settings too");
    }

    [Fact]
    public void A_change_clients_are_made_from__and_a_deletion__are_recorded_as_events()
    {
        var instance = Instance();

        instance.Update(_provider, "renamed", null, null, null, credentialChanged: false, _now);
        instance.DomainEvents.Should().BeEmpty("a rename changes no client");
        instance.Update(_provider, null, null, null, null, credentialChanged: true, _now);
        instance.Delete(_now);

        var events = instance.TakeDomainEvents();
        events.Should().Equal(
            new InstanceClientsChanged(instance.Id, instance.WorkspaceId, "acme", "renamed", 2, Deleted: false, _now),
            new InstanceClientsChanged(instance.Id, instance.WorkspaceId, "acme", "renamed", 2, Deleted: true, _now));
        instance.DomainEvents.Should().BeEmpty("each event is handed over once");
    }

    [Fact]
    public void A_credential__is_kept_as_a_reference_and_a_masked_end()
    {
        var instance = Instance();

        instance.UseCredential("secret-ref-1", "sk-live-0123456789abcd");

        instance.SecretRef.Should().Be("secret-ref-1");
        instance.CredentialHint.Should().Be("••••abcd");
        ProviderInstance.Mask("short").Should().Be("••••", "a short credential would be told by its end");
    }

    [Fact]
    public void A_model__can_be_disabled_and_enabled_again()
    {
        var instance = Instance();

        instance.SetModelEnabled("acme-chat", enabled: false, _now);
        instance.SetModelEnabled("acme-chat", enabled: true, _now);
        instance.SetModelEnabled("acme-chat", enabled: false, _now);

        instance.Models.Should().ContainSingle().Which.Enabled.Should().BeFalse();
    }

    [Fact]
    public void A_manual_model__needs_a_capability_and_a_context_size_and_is_unique()
    {
        var instance = Instance();

        var invalid = instance.AddManualModel(" ", ModelCapabilities.None, 0, -1, null, _now);
        var embeddingWithoutWidth = instance.AddManualModel("local-embed", ModelCapabilities.Embedding, 512, null, null, _now);
        var added = instance.AddManualModel("local-chat", ModelCapabilities.Chat, 8192, 1024, null, _now);
        var again = instance.AddManualModel("local-chat", ModelCapabilities.Chat, 8192, null, null, _now);

        ((ValidationError)invalid.Error).Errors.Select(error => error.Key).Should().BeEquivalentTo("name", "capabilities", "contextWindow", "maxOutputTokens");
        ((ValidationError)embeddingWithoutWidth.Error).Errors.Select(error => error.Key).Should().Equal("embeddingDimensions");
        added.IsSuccess.Should().BeTrue();
        again.Error.Code.Should().Be(ModelsErrorCodes.ModelExists);
        instance.RemoveManualModel("local-chat", _now).IsSuccess.Should().BeTrue();
        instance.RemoveManualModel("local-chat", _now).Error.Code.Should().Be(ModelsErrorCodes.ModelNotFound);
    }
}

[Trait("Category", "Unit")]
public sealed class DefaultModelsTests
{
    private static EffectiveModel Model(ModelCapabilities capabilities, bool enabled = true) => new(new ModelDescriptor("m", capabilities), enabled, ModelSource.Discovered, Stale: false);

    [Fact]
    public void A_default__must_be_enabled_and_capable()
    {
        DefaultCapabilities.CanBeDefault("chat", Model(ModelCapabilities.Chat)).IsSuccess.Should().BeTrue();
        DefaultCapabilities.CanBeDefault("vision", Model(ModelCapabilities.Chat | ModelCapabilities.Vision)).IsSuccess.Should().BeTrue();
        DefaultCapabilities.CanBeDefault("vision", Model(ModelCapabilities.Chat)).Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        DefaultCapabilities.CanBeDefault("chat", Model(ModelCapabilities.Chat, enabled: false)).Error.Code.Should().Be(ModelsErrorCodes.ModelDisabled);
        DefaultCapabilities.CanBeDefault("embedding", null).Error.Code.Should().Be(ModelsErrorCodes.ModelNotFound);
        DefaultCapabilities.CanBeDefault("telepathy", Model(ModelCapabilities.Chat)).Error.Code.Should().Be(ModelsErrorCodes.ReferenceInvalid);
    }

    [Fact]
    public void There_is_one_default_per_capability()
    {
        DefaultCapabilities.All.Select(entry => entry.Name).Should().OnlyHaveUniqueItems()
            .And.Equal("chat", "embedding", "rerank", "vision", "speech-to-text", "text-to-speech", "document-ocr");
        DefaultCapabilities.NameOf(ModelCapabilities.Embedding).Should().Be("embedding");
        DefaultCapabilities.NameOf(ModelCapabilities.Vision).Should().Be("vision");
        DefaultCapabilities.NameOf(ModelCapabilities.Tools).Should().BeNull();
    }

    [Fact]
    public void Pointing_a_default_elsewhere__replaces_it()
    {
        var row = new DefaultModel(WorkspaceId.New(IdFactory.System), "chat", ModelRef.Parse("a@main@acme"), DateTimeOffset.UnixEpoch);

        row.Point(ModelRef.Parse("b@other@acme"), DateTimeOffset.UnixEpoch.AddDays(1));

        row.Reference.Should().Be(ModelRef.Parse("b@other@acme"));
        row.UpdatedAt.Should().Be(DateTimeOffset.UnixEpoch.AddDays(1));
    }
}

[Trait("Category", "Unit")]
public sealed class ModelCatalogMergerTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New(IdFactory.System);
    private static readonly Guid _instance = IdFactory.System.NewGuid();

    [Fact]
    public void Discovered_and_preset__are_united__and_presets_fill_what_the_listing_leaves_out()
    {
        IReadOnlyList<ModelDescriptor> discovered = [new("chat", ModelCapabilities.None), new("only-listed", ModelCapabilities.Chat)];
        IReadOnlyList<ModelDescriptor> presets = [new("chat", ModelCapabilities.Chat, ContextWindow: 8192, MaxOutputTokens: 512, EmbeddingDimensions: null, SelectableDimensions: [256], TokenizerId: "o200k"), new("only-preset", ModelCapabilities.Embedding, EmbeddingDimensions: 64)];

        var merged = ModelCatalogMerger.Merge(discovered, presets, []);

        merged.Select(model => (model.Descriptor.Name, model.Source)).Should().Equal(("chat", ModelSource.Discovered), ("only-listed", ModelSource.Discovered), ("only-preset", ModelSource.Preset));
        merged[0].Descriptor.Should().Be(presets[0], "the listing knew nothing more than the name");
    }

    [Fact]
    public void Without_a_listing__the_presets_are_the_models()
    {
        var merged = ModelCatalogMerger.Merge(null, [new("p", ModelCapabilities.Chat)], []);

        merged.Should().ContainSingle().Which.Source.Should().Be(ModelSource.Preset);
    }

    [Fact]
    public void An_override__changes_capabilities_and_the_disabled_flag_applies()
    {
        var entry = InstanceModel.Override(_instance, _workspace, "chat");
        entry.Capabilities = ModelCapabilities.Chat | ModelCapabilities.Vision;
        entry.ContextWindow = 1000;
        entry.MaxOutputTokens = 100;
        entry.Dimensions = null;
        entry.TokenizerId = "custom";
        entry.Enabled = false;

        var model = ModelCatalogMerger.Merge([new("chat", ModelCapabilities.Chat, ContextWindow: 8192)], [], [entry]).Single();

        model.Enabled.Should().BeFalse();
        model.Descriptor.Capabilities.Should().Be(ModelCapabilities.Chat | ModelCapabilities.Vision);
        model.Descriptor.ContextWindow.Should().Be(1000);
        model.Descriptor.TokenizerId.Should().Be("custom");
    }

    [Fact]
    public void Manual_models__are_included_and_replace_a_listed_one_of_the_same_name()
    {
        var manual = InstanceModel.Manual(_instance, _workspace, "chat", ModelCapabilities.Chat | ModelCapabilities.Tools, 32000, null, null);

        var merged = ModelCatalogMerger.Merge([new("chat", ModelCapabilities.Chat)], [], [manual]);

        merged.Should().ContainSingle().Which.Should().Match<EffectiveModel>(model => model.Source == ModelSource.Manual && model.Descriptor.ContextWindow == 32000);
    }

    [Fact]
    public void A_model_removed_upstream__with_an_override__is_kept_and_flagged()
    {
        var entry = InstanceModel.Override(_instance, _workspace, "retired");
        entry.Enabled = false;

        var merged = ModelCatalogMerger.Merge([new("current", ModelCapabilities.Chat)], [], [entry]);

        merged.Should().HaveCount(2);
        merged.Single(model => model.Descriptor.Name == "retired").Stale.Should().BeTrue();
        merged.Single(model => model.Descriptor.Name == "current").Stale.Should().BeFalse();
    }
}
