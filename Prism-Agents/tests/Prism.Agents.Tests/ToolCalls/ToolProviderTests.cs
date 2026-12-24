using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.1: a provider's tools run through the pipeline like any other (design 06, section 1): the provider creates its functions for the
/// run, told the tenant, the run, the agent and the user, and the function receives its call's context. A provider that does not create a tool
/// it describes fails the call, which the model is told, and the run goes on.</summary>
[Trait("Category", "Component")]
public sealed class ToolProviderTests
{
    [Fact]
    public async Task A_providers_tool_is_created_for_the_run_and_receives_its_context()
    {
        var provider = new ToolRegistrationTests.PackageProvider();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("weather", new { city = "Oslo" }, "c1"), ScriptedSteps.Answer("Sunny.")], a => a.AddTools(provider, "weather"));
        var cursor = await rig.StartAsync(new RunPrincipal(new UserId("ana")));

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        (await rig.ResultTextAsync(cursor, "c1")).Should().Contain("sunny in Oslo for ana");
        var activation = provider.Activations.Should().ContainSingle().Which;
        (activation.Tenant, activation.Run, activation.Agent, activation.User!.Id).Should().Be((rig.Host.Tenant, cursor.Run, "support", new UserId("ana")));
        rig.Model.Requests[0].Options!.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).Should().Contain("weather");
    }

    [Fact]
    public async Task A_provider_that_does_not_create_a_described_tool_fails_the_call()
    {
        var provider = new HollowProvider();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("ghost", null, "c1"), ScriptedSteps.Answer("It failed.")], a => a.AddTools(provider));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
        (await rig.ResultTextAsync(cursor, "c1")).Should().StartWith("The tool failed.");
    }

    private sealed class HollowProvider : IToolProvider
    {
        public string Name => "hollow";

        public IReadOnlyList<ToolDescriptor> Describe() =>
            [new ToolDescriptor { Name = "ghost", Description = "A tool that is never made.", ParameterSchema = System.Text.Json.JsonElement.Parse("""{"type":"object"}"""), Risk = ToolRisk.ReadOnly }];

        public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AIFunction>>([]);
    }
}
