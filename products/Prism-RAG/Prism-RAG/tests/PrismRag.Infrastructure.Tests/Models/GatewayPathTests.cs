using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Gateway.Testing;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Models;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Models;

/// <summary>The resolver over a real Prism Gateway, in memory, with its scripted provider (C2.1).</summary>
[Trait("Category", "Unit")]
public sealed class GatewayPathTests
{
    private static readonly WorkspaceId _tenant = WorkspaceId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_chat_call__is_answered_by_the_gateways_model_for_the_tenant()
    {
        await using var gateway = await GatewayTestHost.Create().WithTenant(_tenant.ToString()).WithModel("answerer", new ScriptedResponse { Text = "From the gateway." }).BuildAsync();
        var resolver = new GatewayModelResolver(gateway.Gateway, gateway.Catalogue, new Context(), new GatewayModelOptions(), NullLogger<GatewayModelResolver>.Instance);

        var client = await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), "scripted/answerer", Cancellation);
        var answer = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")], cancellationToken: Cancellation);

        answer.Text.Should().Be("From the gateway.");
    }

    [Fact]
    public async Task A_model_the_tenant_has_not__is_refused_with_the_gateways_code()
    {
        await using var gateway = await GatewayTestHost.Create().WithTenant(_tenant.ToString()).BuildAsync();
        var resolver = new GatewayModelResolver(gateway.Gateway, gateway.Catalogue, new Context(), new GatewayModelOptions(), NullLogger<GatewayModelResolver>.Instance);

        var act = async () => await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), "nowhere/model", Cancellation);

        (await act.Should().ThrowAsync<ModelUnavailableException>()).Which.Code.Should().StartWith("connection.");
    }

    private sealed class Context : IKnowledgeContext
    {
        public WorkspaceId? Current => _tenant;

        public UserId? User => null;

        public bool IsSystem => false;

        public KnowledgePrincipal? Principal => null;
    }
}
