using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.1, its condition: a run started through <see cref="IAgentRunner"/> executes as an instance of Prism AI Workflow with one
/// configuration line, through the engine's stepper, the model chain above Prism Gateway's scripted model, and the tool pipeline.</summary>
[Trait("Category", "Component")]
public sealed class AgentRunnerOnWorkflowTests
{
    [Fact]
    public async Task A_run_started_through_the_runner_executes_as_an_instance_with_one_configuration_line()
    {
        // The gateway's clock starts now: Prism AI Workflow and the engine run on the system clock, against which a call's deadline is set.
        await using var models = await GatewayTestHost.Create().WithTenant(Runs.Tenant.Value).StartingAt(DateTimeOffset.UtcNow)
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("Order 42 ships today."))
            .BuildAsync();
        var lookup = new FakeTool("find_order", "Finds an order.").Returns("Order 42: shipping today.");
        await using var rig = new WorkflowHostRig();
        var process = await rig.StartAsync("a", o =>
        {
            o.Agents = a => a.Tenancy.SingleTenant(Runs.Tenant.Value);
            o.AgentsBuilder = agents => agents.AddAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").AddTool(lookup, ToolRisk.ReadOnly));
            o.Services += s =>
            {
                s.AddSingleton(models.Gateway);
                s.AddSingleton(models.Catalogue);
            };
        });
        var runner = process.Services.GetRequiredService<IAgentRunner>();

        var result = await runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is my order 42?")] }, Runs.Ct)
            .AsTask().WaitAsync(Runs.Patience, Runs.Ct);

        result.Status.Should().Be(RunStatus.Completed, result.Error?.ToString());
        result.Output.Should().Be("Order 42 ships today.");
        lookup.Calls.Should().ContainSingle("a tool runs once, through the pipeline");
        var instance = await Runs.UntilAsync(() => Runs.InstanceAsync(rig, result.Run), i => i.Status.IsTerminal());
        instance.WorkflowName.Should().Be("agent.support");
        instance.Status.Should().Be(Prism.Workflows.Abstractions.InstanceStatus.Completed);
        var events = new List<RunEvent>();
        await foreach (var e in result.Events)
        {
            events.Add(e);
        }

        events.Select(e => e.Type).Should().ContainInOrder("run.started", "step.started", "model.completed", "tool.started", "tool.completed", "step.completed", "run.completed");
        events.Select(e => e.Sequence).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }
}
