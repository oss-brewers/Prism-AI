using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Gateway;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: what a step needs of the model is asked for in its request (design 05, sections 2 and 3; MDL-4), and a model that lacks it
/// is refused by the gateway before any call.</summary>
[Trait("Category", "Unit")]
public sealed class ModelCapabilityTests
{
    [Fact]
    public void A_step_that_needs_tools_asks_for_the_capability()
    {
        StepModelClientFactory.RequirementsOf([Ask()], WithTool()).Should().Be(ModelCapabilities.Tools);
        StepModelClientFactory.RequirementsOf([Ask()], new ChatOptions { Tools = [new HostedWebSearchTool()] })
            .Should().Be(ModelCapabilities.None, "a tool the provider runs itself is no function declaration");
        StepModelClientFactory.RequirementsOf([Ask()], null).Should().Be(ModelCapabilities.None);
    }

    [Fact]
    public void Structured_output_images_files_and_the_caching_hint_are_asked_for()
    {
        var schema = new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonElement.Parse("""{"type":"object"}"""), "answer") };
        StepModelClientFactory.RequirementsOf([Ask()], schema).Should().Be(ModelCapabilities.StructuredOutput);
        StepModelClientFactory.RequirementsOf([Ask()], new ChatOptions { ResponseFormat = ChatResponseFormat.Json }).Should().Be(ModelCapabilities.None);

        var cached = new ChatOptions { AdditionalProperties = new() { [GatewayKeys.PromptCacheHint] = true } };
        StepModelClientFactory.RequirementsOf([Ask()], cached).Should().Be(ModelCapabilities.PromptCaching);

        ChatMessage With(AIContent content) => new(ChatRole.User, [new TextContent("Look at this."), content]);
        StepModelClientFactory.RequirementsOf([With(new DataContent(new byte[] { 1, 2 }, "image/png"))], null).Should().Be(ModelCapabilities.ImageInput);
        StepModelClientFactory.RequirementsOf([With(new UriContent(new Uri("https://example.test/a.jpg"), "image/jpeg"))], null).Should().Be(ModelCapabilities.ImageInput);
        StepModelClientFactory.RequirementsOf([With(new DataContent(new byte[] { 1 }, "application/pdf"))], null).Should().Be(ModelCapabilities.FileInput);
        StepModelClientFactory.RequirementsOf([With(new UriContent(new Uri("https://example.test/a.pdf"), "application/pdf"))], null).Should().Be(ModelCapabilities.FileInput);
        StepModelClientFactory.RequirementsOf([With(new HostedFileContent("file-1"))], null).Should().Be(ModelCapabilities.FileInput);
    }

    [Fact]
    public async Task A_model_without_the_capability_is_refused_before_the_call_and_the_run_ends_with_ModelFailed()
    {
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("plain", capabilities: ModelCapabilities.Streaming).Enqueue(ScriptedSteps.Answer("never")))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/plain"))
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var chain = Chain(host, context);

        // A tool reaches the step's request after the agent was built, as a tool set that changes does (WP-2.5).
        var call = () => chain.Client.GetResponseAsync([Ask()], WithTool(), Ct);

        var exception = (await call.Should().ThrowAsync<ModelCapabilityException>()).Which;
        exception.Capability.Should().Be(ModelCapabilities.Tools);
        host.Model("plain").Calls.Should().Be(0, "the gateway refuses when the client is asked for, before any provider");
        context.Budget.OpenReservations.Should().Be(0);
        context.Budget.UsedTokens.Should().Be(0, "a refused call uses nothing of the budget");
        var failure = ModelErrorMapper.Map(exception)!;
        (failure.Error.Code, failure.EndReason).Should().Be((AgentErrorCodes.ModelCapabilityMissing, RunEndReason.ModelFailed));
        failure.Error.Metadata!["capability"].Should().Be("Tools");
    }
}
