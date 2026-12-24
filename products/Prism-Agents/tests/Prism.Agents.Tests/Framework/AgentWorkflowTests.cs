using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Framework;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.Tests.Framework;

/// <summary>WP-7.4: workflows of agents (design 04, section 10.4; ORC-3). Governed agents go into the framework's own orchestrations with no
/// adapter code, each turn a run of its own, journalled and limited on its own; a workflow may give its agents one tree and one budget
/// (<see cref="AgentWorkflowTree"/>); and a failure of one agent surfaces as the framework reports a failed executor.</summary>
[Trait("Category", "Component")]
public sealed class AgentWorkflowTests
{
    [Fact]
    public async Task A_sequential_workflow_of_governed_agents_completes()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("Order 42 is late.")], [ScriptedSteps.Answer("Its carrier lost it.")]);
        var workflow = AgentWorkflowBuilder.BuildSequential(Agent(rig, "support"), Agent(rig, "researcher"));

        var (output, failures) = await RunAsync(workflow);

        failures.Should().BeEmpty();
        output!.Last().Text.Should().Be("Its carrier lost it.");
        var runs = await RunsAsync(rig);
        runs.Select(r => (r.AgentName, r.Status)).Should().BeEquivalentTo([("support", RunStatus.Completed), ("researcher", RunStatus.Completed)]);
    }

    [Fact]
    public async Task A_concurrent_workflow_of_governed_agents_completes()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("Support: refund it.")], [ScriptedSteps.Answer("Research: the carrier lost it.")]);
        var workflow = AgentWorkflowBuilder.BuildConcurrent([Agent(rig, "support"), Agent(rig, "researcher")]);

        var (output, failures) = await RunAsync(workflow);

        failures.Should().BeEmpty();
        output!.Select(m => m.Text).Should().Contain(["Support: refund it.", "Research: the carrier lost it."]);
        (await RunsAsync(rig)).Should().HaveCount(2).And.OnlyContain(r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task Each_agents_run_is_journalled_and_limited_on_its_own()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("First.").WithUsage(40, 4)], [ScriptedSteps.Answer("Second.").WithUsage(70, 7)],
            support: a => a.WithLimits(l => l with { MaxSteps = 5 }), researcher: a => a.WithLimits(l => l with { MaxSteps = 3 }));

        await RunAsync(AgentWorkflowBuilder.BuildSequential(Agent(rig, "support"), Agent(rig, "researcher")));

        var runs = (await RunsAsync(rig)).ToDictionary(r => r.AgentName);
        (runs["support"].Limits.MaxSteps, runs["researcher"].Limits.MaxSteps).Should().Be((5, 3));
        (runs["support"].InputTokens, runs["researcher"].InputTokens).Should().Be((40L, 70L), "each run counts its own model call");
        foreach (var run in runs.Values)
        {
            (await rig.Journal.ReadAsync(run.Tenant, run.Id, 0, Ct)).Step!.Response.AgentName.Should().Be(run.AgentName, "each run has its own journal");
        }
    }

    [Fact]
    public async Task A_shared_budget_bounds_the_workflow()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("Spent most of it.").WithUsage(400, 100)], [ScriptedSteps.Answer("With what was left.").WithUsage(300, 50)],
            support: a => a.WithLimits(l => l with { MaxTokens = 600 }), researcher: a => a.WithLimits(l => l with { MaxTokens = 600 }));
        var tree = await AgentWorkflowTree.BeginAsync(rig.Host.Services, "triage", RunLimits.Default with { MaxTokens = 1_000 }, ct: Ct);
        await using (tree)
        {
            using (tree.Enter())
            {
                var (_, failures) = await RunAsync(AgentWorkflowBuilder.BuildSequential(Agent(rig, "support"), Agent(rig, "researcher")));
                failures.Should().BeEmpty();
            }
        }

        var runs = (await RunsAsync(rig)).ToDictionary(r => r.AgentName);
        runs["triage"].Should().Match<RunRecord>(r => r.Status == RunStatus.Completed && r.ParentRun == null, "the tree's root stands for the workflow");
        runs["support"].Should().Match<RunRecord>(r => r.ParentRun == tree.Root && r.RootRun == tree.Root && r.Limits.MaxTokens == 600);
        runs["researcher"].Should().Match<RunRecord>(r => r.ParentRun == tree.Root && r.Limits.MaxTokens == 500, "it reserved what the workflow had left");
        var spent = (await new Prism.Agents.Orchestration.TreeBudget(rig.Runs, rig.Journal).ReadAsync(tree.Tenant, tree.Root, Ct)).Subtree(tree.Root);
        spent.Tokens.Should().Be(850).And.BeLessThanOrEqualTo(1_000);
    }

    [Fact]
    public async Task A_workflow_whose_budget_is_spent_refuses_its_next_agent()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("Spent it all.").WithUsage(400, 100)], [ScriptedSteps.Answer("unused")]);
        var tree = await AgentWorkflowTree.BeginAsync(rig.Host.Services, "triage", RunLimits.Default with { MaxTokens = 500 }, ct: Ct);
        await using (tree)
        {
            using (tree.Enter())
            {
                var (_, failures) = await RunAsync(AgentWorkflowBuilder.BuildSequential(Agent(rig, "support"), Agent(rig, "researcher")));
                Codes(failures).Should().Equal([AgentErrorCodes.RunTokenBudget], "the next agent was refused with the budget's reason");
            }
        }

        (await RunsAsync(rig)).Select(r => r.AgentName).Should().BeEquivalentTo(["triage", "support"], "the refused agent's run was never created");
    }

    [Fact]
    public async Task A_failure_of_one_agent_surfaces_as_the_framework_reports_it()
    {
        await using var rig = await WorkflowRigAsync([ScriptedSteps.Answer("Fine.")], [ScriptedSteps.ToolCall("lookup", null, "l1"), ScriptedSteps.Answer("unused")],
            researcher: a => a.WithLimits(l => l with { MaxSteps = 1 }));

        var (_, failures) = await RunAsync(AgentWorkflowBuilder.BuildSequential(Agent(rig, "support"), Agent(rig, "researcher")));

        failures.Should().NotBeEmpty("the framework reports the failed executor");
        Codes(failures).Should().Equal([AgentErrorCodes.RunStepLimit], "the failed run's reason travels with the failure");
        (await RunsAsync(rig)).Single(r => r.AgentName == "researcher").EndReason.Should().Be(RunEndReason.StepLimit);
    }

    private static Task<Rig> WorkflowRigAsync(ScriptedResponse[] supportScript, ScriptedResponse[] researcherScript, Action<Prism.Agents.Definition.AgentBuilder>? support = null,
        Action<Prism.Agents.Definition.AgentBuilder>? researcher = null)
    {
        var lookup = new FakeTool("lookup", "Looks something up.").Returns("found");
        return Steppers.RigAsync(supportScript, a =>
        {
            a.WithParameters(p => p with { MaxOutputTokens = 50 });
            support?.Invoke(a);
        }, h => h.WithModel("other", researcherScript).WithTool(lookup).WithAgent("researcher", a =>
        {
            a.WithInstructions("You research.").UseModel("scripted/other").AddTool(lookup, ToolRisk.ReadOnly).WithParameters(p => p with { MaxOutputTokens = 50 });
            researcher?.Invoke(a);
        }), runHost: true);
    }

    // The codes of the errors of the governed runs among what the framework reported, whatever wraps them.
    private static List<string> Codes(IEnumerable<object> failures)
    {
        static IEnumerable<Exception> Chain(Exception? e)
        {
            for (; e is not null; e = e.InnerException)
            {
                yield return e;
            }
        }

        return [.. failures.OfType<Exception>().SelectMany(Chain).OfType<AgentException>().Select(e => e.Error.Code).Distinct()];
    }

    private static AIAgent Agent(Rig rig, string name) => rig.Host.Services.GetRequiredKeyedService<AIAgent>(name);

    private static async Task<IReadOnlyList<RunRecord>> RunsAsync(Rig rig) => (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items;

    // Runs a workflow to its output, or to its failure: the output, and every failure the framework reported.
    private static async Task<(List<ChatMessage>? Output, List<object> Failures)> RunAsync(Workflow workflow)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") }, cancellationToken: patience.Token);
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        var failures = new List<object>();
        await foreach (var e in run.WatchStreamAsync(patience.Token))
        {
            switch (e)
            {
                case WorkflowOutputEvent { Data: List<ChatMessage> messages }:
                    return (messages, failures);
                case ExecutorFailedEvent failed:
                    failures.Add((object?)failed.Data ?? failed);
                    break;
                case WorkflowErrorEvent error:
                    failures.Add((object?)error.Data ?? error);
                    return (null, failures);
            }
        }

        return (null, failures);
    }
}
