using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Tests;

[Trait("Category", "Unit")]
public sealed class SettingsSchemaTests
{
    private static readonly JsonSchemaDocument _schema = JsonSchemaDocument.Parse("""
        {
          "type": "object",
          "required": ["endpoint"],
          "properties": {
            "endpoint": {},
            "retries": { "type": "integer" },
            "temperature": { "type": "number" },
            "audit": { "type": "boolean" }
          }
        }
        """);

    [Fact]
    public void Values_of_each_type__are_accepted_when_they_parse()
    {
        var faults = SettingsSchema.Check(_schema, new Dictionary<string, string> { ["endpoint"] = "any text", ["retries"] = "3", ["temperature"] = "0.25", ["audit"] = "false" });

        faults.Should().BeEmpty("a property without a type is a string");
    }

    [Fact]
    public void A_required_property__must_not_be_blank()
    {
        var faults = SettingsSchema.Check(_schema, new Dictionary<string, string> { ["endpoint"] = "  " }).ToList();

        faults.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("settings.endpoint", "endpoint is required."));
    }

    [Fact]
    public void A_schema_without_properties__refuses_every_setting()
    {
        var faults = SettingsSchema.Check(JsonSchemaDocument.Parse("""{ "type": "object" }"""), new Dictionary<string, string> { ["anything"] = "x" });

        faults.Select(fault => fault.Key).Should().Equal("settings.anything");
        SettingsSchema.Check(JsonSchemaDocument.Empty, new Dictionary<string, string>()).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class ModelsOptionsValidatorTests
{
    [Fact]
    public void Platform_defaults__name_capabilities_with_a_default_and_hold_references()
    {
        var validator = new ModelsOptionsValidator();

        var valid = validator.Validate(null, new ModelsOptions { PlatformDefaults = { ["chat"] = "gpt-4o@main@openai", ["embedding"] = "e@main@openai" } });
        var invalid = validator.Validate(null, new ModelsOptions { PlatformDefaults = { ["telepathy"] = "x@y@z", ["chat"] = "gpt-4o" } });

        valid.Succeeded.Should().BeTrue();
        invalid.Failed.Should().BeTrue();
        invalid.Failures.Should().HaveCount(2);
        invalid.FailureMessage.Should().Contain("Prism:Rag:Models:PlatformDefaults:telepathy names no capability").And.Contain("'gpt-4o', which is not a model reference");
    }
}

[Trait("Category", "Unit")]
public sealed class ProviderInstanceEdgeTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly ModelProviderDescriptor _local = new()
    {
        Id = "local",
        DisplayName = "Local server",
        Capabilities = ModelCapabilities.Chat,
        SettingsSchema = JsonSchemaDocument.Parse("""{ "type": "object", "properties": { "threads": { "type": "integer" } } }"""),
    };

    private static ProviderInstance Instance() =>
        ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _local, "local", new Uri("http://localhost:11434"), null, null, _now).Value;

    [Fact]
    public void A_provider_without_regions__refuses_one__and_a_relative_address_is_refused()
    {
        var created = ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _local, "x", new Uri("/relative", UriKind.Relative), "eu", null, _now);

        ((ValidationError)created.Error).Errors["region"].Should().Equal("Local server has no regions.");
        ((ValidationError)created.Error).Errors.Should().ContainKey("baseUrl");
        Instance().Update(_local, null, new Uri("relative", UriKind.Relative), null, null, credentialChanged: false, _now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void New_settings__replace_the_old_ones_and_are_checked()
    {
        var instance = Instance();

        instance.Update(_local, null, null, null, new Dictionary<string, string> { ["threads"] = "8" }, credentialChanged: false, _now).IsSuccess.Should().BeTrue();
        var refused = instance.Update(_local, null, null, null, new Dictionary<string, string> { ["threads"] = "many" }, credentialChanged: false, _now);

        instance.SettingValues.Should().Equal(new Dictionary<string, string> { ["threads"] = "8" });
        refused.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
        instance.CredentialVersion.Should().Be(2, "the accepted settings raise the version once, as a client is made from them; the refused ones change nothing");
    }

    [Fact]
    public void A_width__is_only_for_an_embedding_model__and_only_manual_models_are_removed()
    {
        var instance = Instance();
        instance.SetModelEnabled("listed", enabled: false, _now);

        var chatWithWidth = instance.AddManualModel("chat", ModelCapabilities.Chat, 1024, null, 512, _now);
        var embedding = instance.AddManualModel("embed", ModelCapabilities.Embedding, 512, null, 384, _now);

        ((ValidationError)chatWithWidth.Error).Errors.Should().ContainKey("embeddingDimensions");
        embedding.IsSuccess.Should().BeTrue();
        instance.RemoveManualModel("listed", _now).Error.Code.Should().Be(ModelsErrorCodes.ModelNotFound, "an override is not a model added by hand");
    }

    [Fact]
    public void The_merger__keeps_what_the_listing_knows__and_an_empty_override_changes_nothing()
    {
        var entry = InstanceModel.Override(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), "chat");

        var model = ModelCatalogMerger.Merge(
            [new("chat", ModelCapabilities.Chat | ModelCapabilities.Tools, ContextWindow: 2048, MaxOutputTokens: 256, EmbeddingDimensions: null, SelectableDimensions: [128], TokenizerId: "own")],
            [new("chat", ModelCapabilities.Chat, ContextWindow: 8192, MaxOutputTokens: 1024, TokenizerId: "preset")],
            [entry]).Single();

        model.Descriptor.Should().Be(new ModelDescriptor("chat", ModelCapabilities.Chat | ModelCapabilities.Tools, 2048, 256, null, model.Descriptor.SelectableDimensions, "own"));
        model.Descriptor.SelectableDimensions.Should().Equal(128);
        model.Enabled.Should().BeTrue();
    }
}

[Trait("Category", "Unit")]
public sealed class ModelDiscoveryTests
{
    private static readonly ModelProviderDescriptor _descriptor = new() { Id = "edge", DisplayName = "Edge", Capabilities = ModelCapabilities.Chat };

    private static ProviderInstance Instance() =>
        ProviderInstance.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), _descriptor, "edge", null, null, null, DateTimeOffset.UnixEpoch).Value;

    private sealed class Listing(Func<IReadOnlyList<ModelDescriptor>> list) : IModelProviderPlugin
    {
        public int Calls { get; private set; }

        public ModelProviderDescriptor Descriptor => _descriptor;

        public Task<ConnectionCheck> CheckConnectionAsync(PrismRag.Abstractions.Models.ProviderInstance instance, CancellationToken cancellationToken) => Task.FromResult(ConnectionCheck.Success());

        public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(PrismRag.Abstractions.Models.ProviderInstance instance, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(list());
        }
    }

    [Fact]
    public async Task A_failing_listing_without_presets__is_a_dependency_failure()
    {
        var discovery = new ModelDiscovery(TimeProvider.System);

        var models = await discovery.ModelsOfAsync(Instance(), new Listing(() => throw new HttpRequestException("down")), refresh: false, TestContext.Current.CancellationToken);

        models.Error.Code.Should().Be(ModelsErrorCodes.ProviderUnavailable);
        models.Error.Kind.Should().Be(ErrorKind.DependencyFailed);
    }

    [Fact]
    public async Task No_listing_and_no_presets__is_an_empty_list()
    {
        var discovery = new ModelDiscovery(TimeProvider.System);

        var models = await discovery.ModelsOfAsync(Instance(), new Listing(() => throw new NotSupportedException()), refresh: false, TestContext.Current.CancellationToken);

        models.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task A_listing__is_kept_ten_minutes_per_credential_version__and_forgotten_on_request()
    {
        var time = new FakeTimeProvider();
        var discovery = new ModelDiscovery(time);
        var plugin = new Listing(() => [new ModelDescriptor("m", ModelCapabilities.Chat)]);
        var instance = Instance();

        await discovery.ModelsOfAsync(instance, plugin, refresh: false, TestContext.Current.CancellationToken);
        await discovery.ModelsOfAsync(instance, plugin, refresh: false, TestContext.Current.CancellationToken);
        time.Advance(ModelDiscovery.CacheDuration + TimeSpan.FromSeconds(1));
        await discovery.ModelsOfAsync(instance, plugin, refresh: false, TestContext.Current.CancellationToken);
        instance.Update(_descriptor, null, null, null, null, credentialChanged: true, time.GetUtcNow()).IsSuccess.Should().BeTrue();
        await discovery.ModelsOfAsync(instance, plugin, refresh: false, TestContext.Current.CancellationToken);
        discovery.Forget(instance.Id);
        await discovery.ModelsOfAsync(instance, plugin, refresh: false, TestContext.Current.CancellationToken);

        plugin.Calls.Should().Be(4, "once, after the cache ran out, after the credential changed, and after it was forgotten");
    }

    [Fact]
    public async Task A_check_the_caller_cancels__is_cancelled_not_reported()
    {
        var checker = new ConnectionChecker(TimeProvider.System);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var provider = new ScriptedModelProvider(new PrismRag.Testing.Plugins.InMemorySecretStore());

        var check = async () => await checker.CheckAsync(provider, new PrismRag.Abstractions.Models.ProviderInstance { Id = "i", ProviderId = "scripted", Settings = new Dictionary<string, string> { ["mode"] = "hang" } }, null, cancellation.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class ProviderFailureTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    [Fact]
    public async Task An_instance_whose_plugin_was_removed__is_reported_and_left_out_of_the_selectors()
    {
        using var owner = await fixture.OwnerAsync();
        var team = WorkspaceId.Parse(fixture.Team);
        Guid id;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(team))
        {
            var removed = new ModelProviderDescriptor { Id = "uninstalled", DisplayName = "Uninstalled", Capabilities = ModelCapabilities.Chat };
            var instance = ProviderInstance.Create(IdFactory.System.NewGuid(), team, removed, "orphan", null, null, null, TimeProvider.System.GetUtcNow()).Value;
            var context = scope.ServiceProvider.GetRequiredService<ModelsDbContext>();
            context.ProviderInstances.Add(instance);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            id = instance.Id;
        }

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"api/v1/provider-instances/{id}/models", null),
            (HttpMethod.Post, $"api/v1/provider-instances/{id}/check", null),
            (HttpMethod.Patch, $"api/v1/provider-instances/{id}", new UpdateProviderInstanceRequest(Name: "renamed")),
            (HttpMethod.Patch, $"api/v1/provider-instances/{id}/models/m", new SetModelEnabledRequest(false)),
            (HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest("m@orphan@uninstalled")),
        })
        {
            using var response = await SendRawAsync(owner, method, path, body);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            response.StatusCode.Should().BeOneOf([HttpStatusCode.BadRequest, HttpStatusCode.NotFound], $"{method} {path}: {text}");
            text.Should().ContainAny(ModelsErrorCodes.ProviderUnknown, ModelsErrorCodes.InstanceNotFound);
        }

        (await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models")).Should().NotContain(model => model.InstanceId == id);
        using var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{id}");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, "an orphaned instance can still be removed");
    }

    [Fact]
    public async Task An_unreachable_provider__answers_unavailable_and_offers_nothing()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(UnreachableModelProvider.ProviderId, $"down-{IdFactory.System.NewGuid():N}"), HttpStatusCode.Created);

        using var models = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/provider-instances/{instance.Id}/models");
        using var enable = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/m", new SetModelEnabledRequest(true));
        using var setDefault = await SendRawAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest($"m@{instance.Name}@{UnreachableModelProvider.ProviderId}"));
        var check = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/check");
        var usable = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models");

        models.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await models.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(ModelsErrorCodes.ProviderUnavailable);
        enable.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        setDefault.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        check.Should().Be(new ConnectionCheckResponse(false, "Unreachable models (testing) could not be reached: No route to host.", null));
        usable.Should().NotContain(model => model.InstanceId == instance.Id, "the other instances still offer theirs");
    }

    [Fact]
    public async Task An_instance_without_a_key__is_told_to_give_one__and_wrong_input_is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner, apiKey: null);

        var check = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/check");
        using var badRegion = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}", new UpdateProviderInstanceRequest(Region: "mars"));
        using var noCapabilities = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/models", new { name = "x", contextWindow = 1024 });
        using var resetUnknown = await SendRawAsync(owner, HttpMethod.Delete, "api/v1/default-models/telepathy");
        using var resetUnset = await SendRawAsync(owner, HttpMethod.Delete, "api/v1/default-models/document-ocr");
        using var removeOnMissing = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}/models/x");
        using var addOnMissing = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}/models", new AddManualModelRequest("x", ["chat"], 1024));
        using var listOnMissing = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}/models");
        using var checkOnMissing = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}/check");
        using var enableOnMissing = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}/models/x", new SetModelEnabledRequest(true));
        using var deleteMissing = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}");

        instance.CredentialHint.Should().BeNull();
        check.Message.Should().Be("Enter an API key.");
        badRegion.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        noCapabilities.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        resetUnknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        resetUnset.StatusCode.Should().Be(HttpStatusCode.NoContent, "resetting a default that is not set changes nothing");
        new[] { removeOnMissing, addOnMissing, listOnMissing, checkOnMissing, enableOnMissing, deleteMissing }.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.NotFound);
    }
}
