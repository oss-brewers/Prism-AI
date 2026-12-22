using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;

namespace PrismRag.Models.Tests;

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class InstanceCommandsTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static readonly Dictionary<string, string> _settings = new() { ["organisation"] = "acme" };

    [Fact]
    public async Task Create__stores_the_secret_and_returns_a_masked_suffix()
    {
        using var owner = await fixture.OwnerAsync();
        using var response = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, "primary", Region: "eu", Settings: _settings, ApiKey: ScriptedModelProvider.ValidKey));
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        text.Should().NotContain(ScriptedModelProvider.ValidKey);
        var created = JsonSerializer.Deserialize<ProviderInstanceResponse>(text, JsonSerializerOptions.Web)!;
        created.CredentialHint.Should().Be("••••7f3a");
        created.Settings.Should().Equal(_settings);
        response.Headers.Location!.ToString().Should().Be($"/api/v1/provider-instances/{created.Id}");

        var read = await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Get, $"api/v1/provider-instances/{created.Id}");
        read.Should().BeEquivalentTo(created);
        (await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{created.Id}/check")).Succeeded.Should().BeTrue("the stored key reaches the provider");
        (await SendAsync<List<ProviderInstanceResponse>>(owner, HttpMethod.Get, "api/v1/provider-instances")).Should().Contain(instance => instance.Id == created.Id);
    }

    [Fact]
    public async Task Update_without_a_credential__keeps_the_old_secret()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        var renamed = await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}", new UpdateProviderInstanceRequest(Name: $"renamed-{IdFactory.System.NewGuid():N}"));
        var check = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/check");
        var rekeyed = await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}", new UpdateProviderInstanceRequest(ApiKey: "another-key-0000-9999")); // secret-scan:ignore — a fixture key
        var after = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/check");

        renamed.CredentialVersion.Should().Be(1);
        renamed.CredentialHint.Should().Be(instance.CredentialHint);
        check.Succeeded.Should().BeTrue();
        rekeyed.CredentialVersion.Should().Be(2);
        rekeyed.CredentialHint.Should().Be("••••9999");
        after.Succeeded.Should().BeFalse("the new key is the one used");
    }

    [Fact]
    public async Task Delete__removes_the_secret()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        string reference;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team)))
        {
            reference = (await scope.ServiceProvider.GetRequiredService<ModelsDbContext>().ProviderInstances.FindAsync([instance.Id], TestContext.Current.CancellationToken))!.SecretRef!;
        }

        using var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}");
        using var gone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/provider-instances/{instance.Id}");

        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var reveal = async () => await fixture.Host.App.Services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(reference), TestContext.Current.CancellationToken);
        await reveal.Should().ThrowAsync<Exception>("the credential went with its instance");
    }

    [Fact]
    public async Task A_duplicate_name__is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        using var again = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, instance.Name));
        var other = await InstanceAsync(owner);
        using var rename = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{other.Id}", new UpdateProviderInstanceRequest(Name: instance.Name));

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(ModelsErrorCodes.InstanceNameTaken);
        rename.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Only_owners_and_admins__manage_instances()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        using var editor = await fixture.MemberAsync("editor");

        using var create = await SendRawAsync(editor, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, "editors-own"));
        using var list = await SendRawAsync(editor, HttpMethod.Get, "api/v1/provider-instances");
        using var delete = await SendRawAsync(editor, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}");
        var catalogue = await SendAsync<List<ModelProviderResponse>>(editor, HttpMethod.Get, "api/v1/model-providers");
        var usable = await SendAsync<List<UsableModelResponse>>(editor, HttpMethod.Get, "api/v1/models?capability=chat");

        create.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        delete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        catalogue.Should().Contain(provider => provider.Id == ScriptedModelProvider.ProviderId && provider.Capabilities.Contains("embedding") && provider.Regions.Contains("eu"));
        catalogue.Single(provider => provider.Id == ScriptedModelProvider.ProviderId).SettingsSchema.GetProperty("properties").TryGetProperty("mode", out _).Should().BeTrue();
        usable.Should().Contain(model => model.InstanceId == instance.Id, "every member sees the models a feature may choose");
    }

    [Fact]
    public async Task An_instance_of_an_unknown_provider__or_with_invalid_settings__is_refused()
    {
        using var owner = await fixture.OwnerAsync();

        using var unknown = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest("no-such-provider", "x"));
        using var invalid = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, "x", Region: "mars", Settings: new Dictionary<string, string> { ["retries"] = "many" }));
        using var missing = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{IdFactory.System.NewGuid()}", new UpdateProviderInstanceRequest(Name: "y"));

        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(ModelsErrorCodes.ProviderUnknown);
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await invalid.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        problem.Should().Contain("settings.retries").And.Contain("region").And.Contain(ModelsErrorCodes.Invalid);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class CheckConnectionTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private const string WrongKey = "wrong-key-abcdef-123456";

    [Fact]
    public async Task A_saved_instance__checks_successfully()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        var check = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/check");

        check.Should().Be(new ConnectionCheckResponse(true, null, 12));
    }

    [Fact]
    public async Task An_invalid_key__gives_a_clear_error_without_echoing_the_key()
    {
        using var owner = await fixture.OwnerAsync();

        using var response = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest(ScriptedModelProvider.ProviderId, ApiKey: WrongKey));
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var check = JsonSerializer.Deserialize<ConnectionCheckResponse>(text, JsonSerializerOptions.Web)!;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        check.Succeeded.Should().BeFalse();
        check.Message.Should().Be("The provider refused the key ••••.");
        text.Should().NotContain(WrongKey);
    }

    [Fact]
    public async Task An_unsaved_configuration__is_checked_and_not_kept()
    {
        using var owner = await fixture.OwnerAsync();
        var before = (await SendAsync<List<ProviderInstanceResponse>>(owner, HttpMethod.Get, "api/v1/provider-instances")).Count;

        var good = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest(ScriptedModelProvider.ProviderId, ApiKey: ScriptedModelProvider.ValidKey));
        var none = await SendAsync<ConnectionCheckResponse>(owner, HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest(ScriptedModelProvider.ProviderId));
        using var invalid = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest(ScriptedModelProvider.ProviderId, Settings: new Dictionary<string, string> { ["mode"] = "sideways" }));
        using var unknown = await SendRawAsync(owner, HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest("nobody"));

        good.Succeeded.Should().BeTrue();
        none.Message.Should().Be("Enter an API key.");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync<List<ProviderInstanceResponse>>(owner, HttpMethod.Get, "api/v1/provider-instances")).Should().HaveCount(before);
    }

    [Fact]
    public async Task A_provider_that_does_not_answer__fails_after_seven_seconds()
    {
        var time = new FakeTimeProvider();
        var checker = new ConnectionChecker(time);
        var provider = fixture.Provider;
        var instance = new ProviderInstance { Id = "i", ProviderId = ScriptedModelProvider.ProviderId, Settings = new Dictionary<string, string> { ["mode"] = "hang" } };

        var checking = checker.CheckAsync(provider, instance, credential: null, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        checking.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(6.9));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        checking.IsCompleted.Should().BeFalse("seven seconds have not passed");
        time.Advance(TimeSpan.FromSeconds(0.2));
        var check = await checking;

        check.Succeeded.Should().BeFalse();
        check.Message.Should().Be("Scripted models (testing) did not answer within 7 seconds.");
    }

    [Fact]
    public async Task A_provider_that_throws__is_reported_without_the_credential()
    {
        var checker = new ConnectionChecker(TimeProvider.System);
        var failing = new ThrowingProvider(fixture.Provider.Descriptor, $"connect failed for key {WrongKey}");

        var check = await checker.CheckAsync(failing, new ProviderInstance { Id = "i", ProviderId = "scripted" }, WrongKey, TestContext.Current.CancellationToken);

        check.Should().Be(new ConnectionCheckResponse(false, "Scripted models (testing) could not be reached: connect failed for key ••••", null));
    }

    private sealed class ThrowingProvider(ModelProviderDescriptor descriptor, string message) : IModelProviderPlugin
    {
        public ModelProviderDescriptor Descriptor => descriptor;

        public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new HttpRequestException(message);

        public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new HttpRequestException(message);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class ListModelsTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    [Fact]
    public async Task Discovery__is_cached__and_a_refresh_bypasses_the_cache()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var path = $"api/v1/provider-instances/{instance.Id}/models";

        var first = fixture.Provider.Listings;
        var models = await SendAsync<List<InstanceModelResponse>>(owner, HttpMethod.Get, path);
        await SendAsync<List<InstanceModelResponse>>(owner, HttpMethod.Get, path);
        var cached = fixture.Provider.Listings;
        await SendAsync<List<InstanceModelResponse>>(owner, HttpMethod.Get, path + "?refresh=true");

        cached.Should().Be(first + 1, "the second listing came from the cache");
        fixture.Provider.Listings.Should().Be(first + 2);
        models.Select(model => (model.Name, model.Source)).Should().Equal(
            (ScriptedModelProvider.ChatModel, "discovered"), (ScriptedModelProvider.EmbeddingModel, "discovered"), (ScriptedModelProvider.PresetOnlyModel, "preset"));
        var chat = models[0];
        chat.Reference.Should().Be($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted");
        chat.ContextWindow.Should().Be(8192, "the preset fills in what the listing leaves out");
        chat.Capabilities.Should().Equal("chat", "streaming", "tools");
        models[1].EmbeddingDimensions.Should().Be(64);
    }

    [Theory]
    [InlineData("presets")]
    [InlineData("failing")]
    public async Task A_provider_without_a_listing__offers_its_presets(string mode)
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["mode"] = mode });

        var models = await SendAsync<List<InstanceModelResponse>>(owner, HttpMethod.Get, $"api/v1/provider-instances/{instance.Id}/models");

        models.Should().HaveCount(3).And.OnlyContain(model => model.Source == "preset");
    }

    [Fact]
    public async Task A_model__is_disabled_and_leaves_the_selectors()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        var disabled = await SendAsync<InstanceModelResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/{ScriptedModelProvider.ChatModel}", new SetModelEnabledRequest(false));
        var usable = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models?capability=chat");
        using var unknown = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/no-such-model", new SetModelEnabledRequest(false));

        disabled.Enabled.Should().BeFalse();
        usable.Where(model => model.InstanceId == instance.Id).Select(model => model.Name).Should().Equal(ScriptedModelProvider.PresetOnlyModel);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync<InstanceModelResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/{ScriptedModelProvider.ChatModel}", new SetModelEnabledRequest(true))).Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task A_manual_model__with_a_slash_in_its_name__is_added_used_and_removed()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        const string Name = "local/llama-3.1-8b";

        var added = await SendAsync<InstanceModelResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/models", new AddManualModelRequest(Name, ["chat", "tools"], 131072, 4096), HttpStatusCode.Created);
        using var duplicate = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/models", new AddManualModelRequest(Name, ["chat"], 1024));
        using var invalid = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/models", new AddManualModelRequest("x", ["telepathy"], 1024));
        var usable = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models?capability=tools");
        using var removed = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}/models/{Name}");
        using var again = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}/models/{Name}");

        added.Source.Should().Be("manual");
        added.Reference.Should().Be($"{Name}@{instance.Name}@scripted");
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        usable.Should().Contain(model => model.Name == Name && model.ContextWindow == 131072);
        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        again.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Usable_models__refuse_an_unknown_capability()
    {
        using var owner = await fixture.OwnerAsync();
        // An instance of its own: the list is not empty whatever order the class's tests run in (D-R1-42).
        await InstanceAsync(owner);

        using var response = await SendRawAsync(owner, HttpMethod.Get, "api/v1/models?capability=telepathy");
        var all = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        all.Should().NotBeEmpty();
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class DefaultModelsEndpointsTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    [Fact]
    public async Task A_default__is_set_read_and_reset()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var chat = $"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted";

        var set = await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/embedding", new SetDefaultModelRequest($"{ScriptedModelProvider.EmbeddingModel}@{instance.Name}@scripted"));
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest(chat));
        var read = await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models");
        using var reset = await SendRawAsync(owner, HttpMethod.Delete, "api/v1/default-models/embedding");
        var after = await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models");

        set.Capability.Should().Be("embedding");
        read.Select(entry => entry.Capability).Should().Equal("chat", "embedding", "rerank", "vision", "speech-to-text", "text-to-speech", "document-ocr");
        read.Single(entry => entry.Capability == "chat").Model.Should().Be(chat);
        reset.StatusCode.Should().Be(HttpStatusCode.NoContent);
        after.Single(entry => entry.Capability == "embedding").Model.Should().BeNull();
    }

    [Theory]
    [InlineData("embedding", "{chat}", HttpStatusCode.UnprocessableEntity, ModelsErrorCodes.CapabilityMissing)]
    [InlineData("chat", "not a reference", HttpStatusCode.BadRequest, ModelsErrorCodes.ReferenceInvalid)]
    [InlineData("telepathy", "{chat}", HttpStatusCode.BadRequest, ModelsErrorCodes.ReferenceInvalid)]
    [InlineData("chat", "no-such-model@{instance}@scripted", HttpStatusCode.NotFound, ModelsErrorCodes.ModelNotFound)]
    [InlineData("chat", "scripted-chat@nowhere@scripted", HttpStatusCode.NotFound, ModelsErrorCodes.InstanceNotFound)]
    public async Task A_default__must_exist_be_enabled_and_be_able(string capability, string model, HttpStatusCode status, string code)
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = model.Replace("{chat}", $"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted", StringComparison.Ordinal).Replace("{instance}", instance.Name, StringComparison.Ordinal);

        using var response = await SendRawAsync(owner, HttpMethod.Put, $"api/v1/default-models/{capability}", new SetDefaultModelRequest(reference));

        response.StatusCode.Should().Be(status);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(code);
    }

    [Fact]
    public async Task A_disabled_model__cannot_become_a_default()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        await SendAsync<InstanceModelResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/{ScriptedModelProvider.ChatModel}", new SetModelEnabledRequest(false));

        using var response = await SendRawAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted"));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_default__follows_its_instance_when_renamed_and_goes_when_it_is_deleted()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/rerank", new SetDefaultModelRequest($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted"), HttpStatusCode.UnprocessableEntity);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/text-to-speech", new SetDefaultModelRequest($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted"), HttpStatusCode.UnprocessableEntity);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted"));
        var newName = $"renamed-{IdFactory.System.NewGuid():N}";

        await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}", new UpdateProviderInstanceRequest(Name: newName));
        var renamed = (await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models")).Single(entry => entry.Capability == "chat").Model;
        using var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}");
        var after = (await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models")).Single(entry => entry.Capability == "chat").Model;

        renamed.Should().Be($"{ScriptedModelProvider.ChatModel}@{newName}@scripted");
        after.Should().BeNull();
    }

    [Fact]
    public async Task A_new_workspace__receives_the_platform_defaults()
    {
        using var owner = await fixture.SignedInAsync(ModelsHost.Email);
        var workspace = await owner.V1.Workspaces.PostAsync(new PrismRag.Client.Generated.Models.CreateWorkspaceRequest { Name = $"Fresh {IdFactory.System.NewGuid():N}" }, cancellationToken: TestContext.Current.CancellationToken);
        owner.Workspace = workspace!.Id;

        await Eventually.BecomesTrueAsync(
            async () => (await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models")).Single(entry => entry.Capability == "chat").Model == ModelsHost.PlatformChatDefault,
            "the workspace starts with the operator's default chat model",
            cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_feature_given_no_model__resolves_the_default()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/vision", new SetDefaultModelRequest($"{ScriptedModelProvider.ChatModel}@{instance.Name}@scripted"), HttpStatusCode.UnprocessableEntity);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/embedding", new SetDefaultModelRequest($"{ScriptedModelProvider.EmbeddingModel}@{instance.Name}@scripted"));
        var team = WorkspaceId.Parse(fixture.Team);

        Result<ModelRef> embedding;
        Result<ModelRef> speech;
        Result<ModelRef> tools;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(team))
        {
            var defaults = scope.ServiceProvider.GetRequiredService<DefaultModelsService>();
            embedding = await defaults.ResolveDefaultAsync(team, ModelCapabilities.Embedding, TestContext.Current.CancellationToken);
            speech = await defaults.ResolveDefaultAsync(team, ModelCapabilities.SpeechToText, TestContext.Current.CancellationToken);
            tools = await defaults.ResolveDefaultAsync(team, ModelCapabilities.Tools, TestContext.Current.CancellationToken);
        }

        embedding.Value.Should().Be(new ModelRef(ScriptedModelProvider.EmbeddingModel, instance.Name, "scripted"));
        speech.Error.Code.Should().Be(ModelsErrorCodes.NotConfigured);
        tools.Error.Code.Should().Be(ModelsErrorCodes.ReferenceInvalid);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class ModelsSecretLeakTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    [Fact]
    public async Task No_response_log_record_or_span__holds_the_key()
    {
        const string Key = "sk-fixture-leak-check-31415926";
        using var owner = await fixture.OwnerAsync();
        var bodies = new List<string>();

        async Task CallAsync(HttpMethod method, string path, object? body = null)
        {
            using var response = await SendRawAsync(owner, method, path, body);
            bodies.Add(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        await CallAsync(HttpMethod.Post, "api/v1/provider-instances/check", new CheckConnectionRequest(ScriptedModelProvider.ProviderId, ApiKey: Key));
        await CallAsync(HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, $"leak-{IdFactory.System.NewGuid():N}", ApiKey: Key));
        var created = JsonSerializer.Deserialize<ProviderInstanceResponse>(bodies[^1], JsonSerializerOptions.Web)!;
        await CallAsync(HttpMethod.Post, $"api/v1/provider-instances/{created.Id}/check");
        await CallAsync(HttpMethod.Get, $"api/v1/provider-instances/{created.Id}");
        await CallAsync(HttpMethod.Get, "api/v1/provider-instances");
        await CallAsync(HttpMethod.Get, $"api/v1/provider-instances/{created.Id}/models");
        await CallAsync(HttpMethod.Patch, $"api/v1/provider-instances/{created.Id}", new UpdateProviderInstanceRequest(ApiKey: Key + "-2"));
        await CallAsync(HttpMethod.Get, "api/v1/admin/audit");
        await CallAsync(HttpMethod.Delete, $"api/v1/provider-instances/{created.Id}");

        bodies.Should().HaveCount(9).And.NotContain(body => body.Contains(Key, StringComparison.Ordinal));
        bodies[0].Should().Contain("refused the key ••••", "the check failed with the fixture key");
        fixture.Logs.Should().NotContain(message => message.Contains(Key, StringComparison.Ordinal));
        fixture.Tags.Should().NotBeEmpty().And.NotContain(tag => tag.Contains(Key, StringComparison.Ordinal));
    }
}
