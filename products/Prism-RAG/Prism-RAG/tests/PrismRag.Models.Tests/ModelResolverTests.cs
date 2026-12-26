using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;

namespace PrismRag.Models.Tests;

/// <summary>Runs code against the host's model resolver, in a workspace's scope or in none.</summary>
internal static class Resolution
{
    private static readonly ModelUse _use = new("tests.resolution");

    public static ModelUse Use => _use;

    public static async Task<T> InAsync<T>(ModelsHost fixture, WorkspaceId? workspace, Func<IPlatformModelResolver, Task<T>> act, WorkspaceRole? role = null)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var open = workspace is { } id ? WorkspaceScope.Begin(id, role: role) : null;
        return await act(scope.ServiceProvider.GetRequiredService<IPlatformModelResolver>());
    }

    public static async Task<ModelResolutionException> FailsAsync(ModelsHost fixture, WorkspaceId workspace, Func<IPlatformModelResolver, Task> act)
    {
        var failing = () => InAsync(fixture, workspace, async resolver =>
        {
            await act(resolver);
            return true;
        });
        return (await failing.Should().ThrowAsync<ModelResolutionException>()).Which;
    }

    public static ModelRef Reference(ProviderInstanceResponse instance, string model) => new(model, instance.Name, ScriptedModelProvider.ProviderId);
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class ModelResolverTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Team => WorkspaceId.Parse(fixture.Team);

    [Fact]
    public async Task A_chat_model__gives_a_chat_client__kept_for_the_next_call()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);

        var (answer, first, second) = await Resolution.InAsync(fixture, Team, async resolver =>
        {
            using var client = await resolver.GetChatClientAsync(reference, Resolution.Use, Cancellation);
            var scripted = client.GetService<ScriptedChatClient>()!;
            scripted.Reply("Resolved.");
            var response = await client.GetResponseAsync("Hello?", cancellationToken: Cancellation);
            using var again = await resolver.GetChatClientAsync(reference, Resolution.Use, Cancellation);
            return (response.Text, scripted, again.GetService<ScriptedChatClient>());
        });

        answer.Should().Be("Resolved.");
        second.Should().BeSameAs(first, "the provider's client is kept, and disposing what was handed out leaves it open");
        fixture.Host.App.Services.GetRequiredService<ModelClientCache>().CountOf(instance.Id).Should().Be(1);
    }

    [Fact]
    public async Task An_embedding_model__gives_an_embedding_generator()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        var vectors = await Resolution.InAsync(fixture, Team, async resolver =>
        {
            using var generator = await resolver.GetEmbeddingGeneratorAsync(Resolution.Reference(instance, ScriptedModelProvider.EmbeddingModel), Resolution.Use, Cancellation);
            return await generator.GenerateAsync(["first", "second"], cancellationToken: Cancellation);
        });

        vectors.Should().HaveCount(2);
        vectors.Should().OnlyContain(vector => vector.Vector.Length == 64);
    }

    [Fact]
    public async Task A_model_that_cannot_do_what_is_asked__is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        await SendAsync<InstanceModelResponse>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance.Id}/models", new AddManualModelRequest("scripted-rerank", ["rerank"], 512), HttpStatusCode.Created);
        var chat = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);

        var embedding = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetEmbeddingGeneratorAsync(chat, Resolution.Use, Cancellation).AsTask());
        var vision = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetChatClientAsync(chat, Resolution.Use with { Requires = ModelCapabilities.Vision }, Cancellation).AsTask());
        var rerank = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetRerankerAsync(Resolution.Reference(instance, "scripted-rerank"), Resolution.Use, Cancellation).AsTask());

        embedding.Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        embedding.Error.Message.Should().Contain("embedding");
        vision.Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        vision.Error.Message.Should().Contain("vision");
        rerank.Error.Code.Should().Be(ModelsErrorCodes.CapabilityMissing);
        rerank.Error.Message.Should().Contain("makes no rerankers", "the model is said to rerank, but its provider makes no reranker");
    }

    [Fact]
    public async Task A_disabled_model__is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        await SendAsync<InstanceModelResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/{ScriptedModelProvider.ChatModel}", new SetModelEnabledRequest(false));

        var failure = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetChatClientAsync(Resolution.Reference(instance, ScriptedModelProvider.ChatModel), Resolution.Use, Cancellation).AsTask());

        failure.Error.Code.Should().Be(ModelsErrorCodes.ModelDisabled);
    }

    [Fact]
    public async Task An_unknown_instance_or_model__is_not_found()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);

        var noInstance = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetChatClientAsync(new ModelRef(ScriptedModelProvider.ChatModel, "nowhere", "scripted"), Resolution.Use, Cancellation).AsTask());
        var noModel = await Resolution.FailsAsync(fixture, Team, resolver => resolver.DescribeAsync(Resolution.Reference(instance, "no-such-model"), Cancellation).AsTask());

        noInstance.Error.Code.Should().Be(ModelsErrorCodes.InstanceNotFound);
        noInstance.Error.Kind.Should().Be(ErrorKind.NotFound);
        noModel.Error.Code.Should().Be(ModelsErrorCodes.ModelNotFound);
    }

    [Fact]
    public async Task A_use_that_names_no_model__takes_the_workspace_default()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = Resolution.Reference(instance, ScriptedModelProvider.EmbeddingModel);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/embedding", new SetDefaultModelRequest(reference.ToString()));

        var (resolved, description, vectors) = await Resolution.InAsync(fixture, Team, async resolver =>
        {
            var resolvedDefault = await resolver.ResolveDefaultAsync(ModelCapabilities.Embedding, Cancellation);
            var described = await resolver.DescribeAsync(resolvedDefault, Cancellation);
            using var generator = await resolver.GetEmbeddingGeneratorAsync(null, Resolution.Use, Cancellation);
            return (resolvedDefault, described, await generator.GenerateAsync(["text"], cancellationToken: Cancellation));
        });

        resolved.Should().Be(reference);
        description.EmbeddingDimensions.Should().Be(64);
        description.ContextWindow.Should().Be(512, "the preset fills in what the listing leaves out");
        vectors.Should().ContainSingle();
    }

    [Fact]
    public async Task Without_a_workspace_default__the_platform_default_applies__and_without_either_nothing_is_configured()
    {
        using var owner = await fixture.OwnerAsync();
        await InstanceAsync(owner, name: "main");
        using (var reset = await SendRawAsync(owner, HttpMethod.Delete, "api/v1/default-models/chat"))
        {
            reset.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var (platform, works) = await Resolution.InAsync(fixture, Team, async resolver =>
        {
            var chat = await resolver.ResolveDefaultAsync(ModelCapabilities.Chat, Cancellation);
            using var client = await resolver.GetChatClientAsync(null, Resolution.Use, Cancellation);
            return (chat, client.GetService<ScriptedChatClient>() is not null);
        });
        var speech = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetSpeechToTextAsync(null, Resolution.Use, Cancellation).AsTask());
        var speaking = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetTextToSpeechAsync(null, Resolution.Use, Cancellation).AsTask());
        var reading = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetDocumentOcrAsync(null, Resolution.Use, Cancellation).AsTask());
        var noDefault = await Resolution.FailsAsync(fixture, Team, resolver => resolver.ResolveDefaultAsync(ModelCapabilities.Tools, Cancellation).AsTask());

        platform.ToString().Should().Be(PlatformChatDefault);
        works.Should().BeTrue();
        speech.Error.Code.Should().Be(ModelsErrorCodes.NotConfigured);
        speaking.Error.Code.Should().Be(ModelsErrorCodes.NotConfigured);
        reading.Error.Code.Should().Be(ModelsErrorCodes.NotConfigured);
        noDefault.Error.Code.Should().Be(ModelsErrorCodes.ReferenceInvalid, "tools are not a capability with a default");
    }

    [Fact]
    public async Task A_changed_or_deleted_instance__frees_its_clients__and_a_new_client_uses_the_change()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);
        var cache = fixture.Host.App.Services.GetRequiredService<ModelClientCache>();
        async Task<ScriptedChatClient> ScriptedAsync() => await Resolution.InAsync(fixture, Team, async resolver =>
        {
            using var client = await resolver.GetChatClientAsync(reference, Resolution.Use, Cancellation);
            return client.GetService<ScriptedChatClient>()!;
        });

        var before = await ScriptedAsync();
        await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}", new UpdateProviderInstanceRequest(Settings: new Dictionary<string, string> { ["organisation"] = "changed" }));
        await Eventually.BecomesTrueAsync(() => Task.FromResult(cache.CountOf(instance.Id) == 0), "the changed-instance event frees the old client", cancellationToken: Cancellation);
        var after = await ScriptedAsync();
        using (var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{instance.Id}"))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        after.Should().NotBeSameAs(before);
        await Eventually.BecomesTrueAsync(() => Task.FromResult(cache.CountOf(instance.Id) == 0), "the deleted-instance event frees the client", cancellationToken: Cancellation);
    }

    [Fact]
    public async Task Outside_any_workspace__a_resolver_that_is_not_bound__refuses()
    {
        var unbound = () => Resolution.InAsync(fixture, null, async resolver => await resolver.ResolveDefaultAsync(ModelCapabilities.Chat, Cancellation));
        var empty = () => Resolution.InAsync(fixture, null, resolver => Task.FromResult(resolver.InWorkspace(default)));

        await unbound.Should().ThrowAsync<InvalidOperationException>();
        await empty.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task A_group_whose_members_cannot_be_used__is_refused__for_a_chat_and_for_its_description()
    {
        using var owner = await fixture.OwnerAsync();
        var first = await InstanceAsync(owner);
        var second = await InstanceAsync(owner);
        var members = new[] { first, second }.Select(instance => Resolution.Reference(instance, ScriptedModelProvider.ChatModel).ToString()).ToList();
        var group = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest($"unusable-{IdFactory.System.NewGuid():N}", members), HttpStatusCode.Created);
        var reference = ModelRef.Parse(group.Reference);
        foreach (var instance in new[] { first, second })
        {
            await SendAsync<InstanceModelResponse>(owner, HttpMethod.Patch, $"api/v1/provider-instances/{instance.Id}/models/{ScriptedModelProvider.ChatModel}", new SetModelEnabledRequest(false));
        }

        var chat = await Resolution.FailsAsync(fixture, Team, resolver => resolver.GetChatClientAsync(reference, Resolution.Use, Cancellation).AsTask());
        var allDisabled = await Resolution.FailsAsync(fixture, Team, resolver => resolver.DescribeAsync(reference, Cancellation).AsTask());
        using (await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/provider-instances/{second.Id}"))
        {
        }

        var oneGone = await Resolution.FailsAsync(fixture, Team, resolver => resolver.DescribeAsync(reference, Cancellation).AsTask());
        var unknownGroup = await Resolution.FailsAsync(fixture, Team, resolver => resolver.DescribeAsync(ModelRef.ForGroup("no-such-group"), Cancellation).AsTask());

        chat.Error.Code.Should().Be(ModelsErrorCodes.ModelDisabled, "the first member's failure is the group's");
        allDisabled.Error.Code.Should().Be(ModelsErrorCodes.ModelDisabled);
        allDisabled.Error.Message.Should().Contain("Every member");
        oneGone.Error.Code.Should().Be(ModelsErrorCodes.InstanceNotFound, "a member whose instance is gone fails, and its failure is the group's when no member is left");
        unknownGroup.Error.Code.Should().Be(ModelsErrorCodes.GroupNotFound);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class SharedResourceResolutionTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Team => WorkspaceId.Parse(fixture.Team);

    [Fact]
    public async Task Resolution_in_the_owning_workspace__succeeds_for_a_member_who_configured_nothing()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);
        await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest(reference.ToString()));
        using var viewer = await fixture.MemberAsync("viewer");

        // A viewer of the team acts on its shared assistant; a job for it runs with no scope and names the owner.
        var asViewer = await Resolution.InAsync(fixture, Team, async resolver => await resolver.ResolveDefaultAsync(ModelCapabilities.Chat, Cancellation), WorkspaceRole.Viewer);
        var asJob = await Resolution.InAsync(fixture, null, async resolver =>
        {
            var bound = resolver.InWorkspace(Team);
            using var client = await bound.GetChatClientAsync(null, Resolution.Use, Cancellation);
            return (await bound.DescribeAsync(reference, Cancellation)).Name;
        });

        asViewer.Should().Be(reference);
        asJob.Should().Be(ScriptedModelProvider.ChatModel);
        using var instances = await SendRawAsync(viewer, HttpMethod.Get, "api/v1/provider-instances");
        instances.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the viewer cannot configure models, and needs not");
    }

    [Fact]
    public async Task Resolution_never_crosses_workspaces()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var reference = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);
        using var other = await fixture.SignedInAsync(ModelsHost.Email);
        var created = await other.V1.Workspaces.PostAsync(new PrismRag.Client.Generated.Models.CreateWorkspaceRequest { Name = $"Elsewhere {IdFactory.System.NewGuid():N}" }, cancellationToken: Cancellation);
        var elsewhere = WorkspaceId.Parse(created!.Id!);

        var unbound = await Resolution.FailsAsync(fixture, elsewhere, resolver => resolver.GetChatClientAsync(reference, Resolution.Use, Cancellation).AsTask());
        var bound = () => Resolution.InAsync(fixture, elsewhere, async resolver => await resolver.InWorkspace(Team).GetChatClientAsync(reference, Resolution.Use, Cancellation));

        unbound.Error.Code.Should().Be(ModelsErrorCodes.InstanceNotFound, "another workspace's instance is not seen");
        await bound.Should().ThrowAsync<InvalidOperationException>("binding to the owner does not lift the scope of another workspace");
    }
}
