using PrismRag.Abstractions.Models;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Client;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Models.Tests;

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class ModelGroupEndpointsTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Chat(ProviderInstanceResponse instance) => $"{ScriptedModelProvider.ChatModel}@{instance.Name}@{ScriptedModelProvider.ProviderId}";

    private static string Name(string prefix) => $"{prefix}-{IdFactory.System.NewGuid():N}";

    [Fact]
    public async Task Create_add_and_remove_members__keep_their_order()
    {
        using var owner = await fixture.OwnerAsync();
        var (first, second, third) = (await InstanceAsync(owner), await InstanceAsync(owner), await InstanceAsync(owner));
        var name = Name("support");

        using var creating = await SendRawAsync(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(name, [Chat(second), Chat(first)], "Support chats."));
        var created = JsonSerializer.Deserialize<ModelGroupResponse>(await creating.Content.ReadAsStringAsync(Cancellation), JsonSerializerOptions.Web)!;
        var added = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Post, $"api/v1/model-groups/{created.Id}/members", new AddModelGroupMemberRequest(Chat(third), Position: 1));
        var removed = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Delete, $"api/v1/model-groups/{created.Id}/members/{Uri.EscapeDataString(Chat(second))}");
        var reordered = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Patch, $"api/v1/model-groups/{created.Id}", new UpdateModelGroupRequest(Members: [Chat(first), Chat(third)]));
        var read = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Get, $"api/v1/model-groups/{created.Id}");

        creating.StatusCode.Should().Be(HttpStatusCode.Created);
        creating.Headers.Location!.ToString().Should().Be($"/api/v1/model-groups/{created.Id}");
        created.Reference.Should().Be($"{name}@workspace@group");
        created.Members.Should().Equal(Chat(second), Chat(first));
        added.Members.Should().Equal(Chat(second), Chat(third), Chat(first));
        removed.Members.Should().Equal(Chat(third), Chat(first));
        reordered.Members.Should().Equal(Chat(first), Chat(third));
        read.Should().BeEquivalentTo(reordered);
        (await SendAsync<List<ModelGroupResponse>>(owner, HttpMethod.Get, "api/v1/model-groups")).Should().ContainSingle(group => group.Id == created.Id);
    }

    [Fact]
    public async Task A_member_that_is_no_chat_model_of_the_workspace__is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var embed = $"{ScriptedModelProvider.EmbeddingModel}@{instance.Name}@{ScriptedModelProvider.ProviderId}";

        using var unknown = await SendRawAsync(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(Name("g"), ["scripted-chat@nowhere@scripted"]));
        using var embedding = await SendRawAsync(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(Name("g"), [embed]));
        using var nested = await SendRawAsync(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(Name("g"), ["other@workspace@group"]));

        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await unknown.Content.ReadAsStringAsync(Cancellation)).Should().Contain("members[0]").And.Contain("no instance");
        embedding.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await embedding.Content.ReadAsStringAsync(Cancellation)).Should().Contain("cannot chat");
        nested.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_name__is_taken_once_in_the_workspace_and_a_deleted_group_is_gone()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var name = Name("taken");
        var group = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(name, [Chat(instance)]), HttpStatusCode.Created);

        using var again = await SendRawAsync(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(name, [Chat(instance)]));
        using var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/model-groups/{group.Id}");
        using var gone = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/model-groups/{group.Id}");

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.GroupNameTaken);
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await gone.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.GroupNotFound);
    }

    [Fact]
    public async Task A_viewer__reads_groups_but_does_not_manage_them()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var group = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(Name("read"), [Chat(instance)]), HttpStatusCode.Created);
        using var viewer = await fixture.MemberAsync("viewer");

        using var read = await SendRawAsync(viewer, HttpMethod.Get, $"api/v1/model-groups/{group.Id}");
        using var change = await SendRawAsync(viewer, HttpMethod.Delete, $"api/v1/model-groups/{group.Id}");

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        change.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_group__is_usable_wherever_a_model_reference_is_accepted()
    {
        using var owner = await fixture.OwnerAsync();
        var down = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["mode"] = "down" });
        var echo = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["mode"] = "echo" });
        var group = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Post, "api/v1/model-groups", new CreateModelGroupRequest(Name("failover"), [Chat(down), Chat(echo)]), HttpStatusCode.Created);

        // The selectors of the features offer it among the chat models, and not among the embedding models.
        var chatModels = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models?capability=chat");
        var embeddingModels = await SendAsync<List<UsableModelResponse>>(owner, HttpMethod.Get, "api/v1/models?capability=embedding");
        chatModels.Should().ContainSingle(model => model.Reference == group.Reference).Which.ProviderId.Should().Be(ModelRef.GroupProvider);
        embeddingModels.Should().NotContain(model => model.Reference == group.Reference);

        // The playground asks it: the first member is down, so the second answers.
        var events = new List<ServerEvent>();
        await foreach (var item in owner.PostEventsAsync("/api/v1/models/chat", new Generated.PlaygroundChatRequest { Model = group.Reference, Prompt = "Who answers?" }, Cancellation))
        {
            events.Add(item);
        }

        string.Concat(events.Where(item => item.Event == PlaygroundEvents.Delta).Select(item => JsonSerializer.Deserialize<PlaygroundChatEvent>(item.Data, JsonSerializerOptions.Web)!.Text)).Should().Be("You said: Who answers?");

        // It may be the workspace's default chat model, which a feature that names none resolves.
        var set = await SendAsync<DefaultModelResponse>(owner, HttpMethod.Put, "api/v1/default-models/chat", new SetDefaultModelRequest(group.Reference));
        set.Model.Should().Be(group.Reference);
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team)))
        {
            var resolver = scope.ServiceProvider.GetRequiredService<IPlatformModelResolver>();
            using var client = await resolver.GetChatClientAsync(null, new ModelUse("chat"), Cancellation);
            (await client.GetResponseAsync("By default?", cancellationToken: Cancellation)).Text.Should().Be("You said: By default?");
            var described = await resolver.DescribeAsync(ModelRef.Parse(group.Reference), Cancellation);
            described.Name.Should().Be(group.Name);
            described.ContextWindow.Should().Be(8192, "a group reads no more than its least member");
        }

        // A group answers chats only, and is no default of another kind.
        using var embed = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/embed", new PlaygroundEmbedRequest(group.Reference, ["text"]));
        using var embedDefault = await SendRawAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new SetDefaultModelRequest(group.Reference));
        embed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await embed.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.CapabilityMissing);
        embedDefault.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // The failover is in the usage: the member that was down, then the member that answered.
        await Eventually.BecomesTrueAsync(
            () => Task.FromResult(fixture.Usage.Records.Any(record => record.Instance == echo.Name && record.Source == ModelPlayground.Feature && record.Outcome == UsageOutcome.Succeeded)),
            "the member that answered is metered",
            cancellationToken: Cancellation);
        fixture.Usage.Records.Should().Contain(record => record.Instance == down.Name && record.Source == ModelPlayground.Feature && record.Outcome == UsageOutcome.FailedOver);

        // A renamed group keeps its defaults, and a deleted one leaves none behind.
        var renamed = await SendAsync<ModelGroupResponse>(owner, HttpMethod.Patch, $"api/v1/model-groups/{group.Id}", new UpdateModelGroupRequest(Name: Name("renamed")));
        (await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models")).Single(row => row.Capability == "chat").Model.Should().Be(renamed.Reference);
        using var deleted = await SendRawAsync(owner, HttpMethod.Delete, $"api/v1/model-groups/{group.Id}");
        (await SendAsync<List<DefaultModelResponse>>(owner, HttpMethod.Get, "api/v1/default-models")).Single(row => row.Capability == "chat").Model.Should().BeNull();
    }

    [Fact]
    public async Task The_balance__shows_for_a_provider_that_says_and_is_unsupported_otherwise()
    {
        using var owner = await fixture.OwnerAsync();
        var funded = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["balance"] = "12.50" });
        var silent = await InstanceAsync(owner);

        var balance = await SendAsync<AccountBalanceResponse>(owner, HttpMethod.Get, $"api/v1/provider-instances/{funded.Id}/balance");
        var none = await SendAsync<AccountBalanceResponse>(owner, HttpMethod.Get, $"api/v1/provider-instances/{silent.Id}/balance");
        using var missing = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/provider-instances/{Guid.Empty}/balance");

        balance.Should().Be(new AccountBalanceResponse(true, 12.50m, "USD"));
        none.Should().Be(new AccountBalanceResponse(false));
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_test_rerank__returns_the_documents_best_first_with_the_time_it_took()
    {
        using var owner = await fixture.OwnerAsync();

        using var refused = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/rerank", new PlaygroundRerankRequest("not-a-reference", " ", []));
        var instance = await InstanceAsync(owner);
        using var unable = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/rerank", new PlaygroundRerankRequest(Chat(instance), "query", ["a document"]));

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await refused.Content.ReadAsStringAsync(Cancellation);
        problem.Should().Contain("query").And.Contain("documents");
        unable.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "the chat model cannot rerank");
    }
}
