using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using Prism.Workflows.Persistence;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.1: the host is embedded with one call, in the host's own process (STA-17; design 08, section 3.1).</summary>
[Trait("Category", "Component")]
public sealed class EmbeddedHostTests
{
    [Fact]
    public async Task The_host_starts_inside_a_generic_host_with_one_call()
    {
        await using var rig = new WorkflowHostRig();
        var process = await rig.StartAsync("one");

        process.Host.Should().BeOfType<PrismWorkflowRunHost>();
        process.Host.Descriptor.Should().Be(new RunHostDescriptor("prism-workflow", true,
            RunHostCapabilities.ApprovalQueue | RunHostCapabilities.ApproverRules | RunHostCapabilities.TenantApprovalPolicy | RunHostCapabilities.OperatorSuspend
            | RunHostCapabilities.Erase));
        process.Services.GetServices<IHostedService>().OfType<DispatcherService>().Should().ContainSingle("the process executes runs");
    }

    [Fact]
    public async Task No_second_process_or_port_is_needed()
    {
        await using var rig = new WorkflowHostRig();
        var process = await rig.StartAsync("one");

        process.Services.GetServices<IHostedService>().Select(s => s.GetType().FullName).Should().NotContain(n => n!.Contains("AspNetCore", StringComparison.Ordinal),
            "no route is mapped and no server listens (STA-17)");
        var stepper = new ScriptedRunStepper();
        var other = await rig.StartProcessAsync("other", stepper);
        var run = await Runs.StartAsync(other, stepper, ScriptedAdvance.Finish());
        (await Runs.EndedAsync(other.Host, run)).Status.Should().Be(RunStatus.Completed, "a run executes in the process that started it");
    }

    [Fact]
    public async Task The_hosts_own_registrations_of_Prism_AI_Workflow_services_are_kept()
    {
        var mine = new InMemoryInstanceStore();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddPrismAgents().UsePrismWorkflowHost(host => host.ConfigureServices(s => s.AddSingleton<IInstanceStore>(mine)));
        using var built = builder.Build();

        // Under the decorator that keeps a claim given back for a version held elsewhere from using up an attempt (WP-9.3).
        built.Services.GetRequiredService<IInstanceStore>().Should().BeOfType<VersionElsewhereInstanceStore>().Which.Inner.Should().BeSameAs(mine);
        built.Services.GetRequiredService<IRunHost>().Should().BeOfType<PrismWorkflowRunHost>();
        built.Services.GetRequiredService<Prism.Workflows.Core.IAuditStore>().Should().BeOfType<SuiteAuditStore>("Prism AI Workflow's audit goes to the one trail");
    }

    [Fact]
    public void The_roles_Starter_and_Worker_each_register_what_they_need_and_no_more()
    {
        static List<Type> Hosted(RunHostRole role)
        {
            var services = new ServiceCollection();
            services.AddPrismAgents().UsePrismWorkflowHost(host => host.RunBackgroundServices(role));
            return [.. services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType ?? d.ImplementationFactory?.Method.ReturnType ?? typeof(object))];
        }

        var worker = new ServiceCollection();
        worker.AddPrismAgents().UsePrismWorkflowHost(host => host.RunBackgroundServices(RunHostRole.Worker));
        var starter = new ServiceCollection();
        starter.AddPrismAgents().UsePrismWorkflowHost(host => host.RunBackgroundServices(RunHostRole.Starter));

        worker.Count(d => d.ServiceType == typeof(DrainService)).Should().Be(1, "a Worker runs the dispatcher and its drain");
        worker.Should().NotContain(d => d.ImplementationType == typeof(StarterShutdownHook));
        starter.Should().NotContain(d => d.ServiceType == typeof(DrainService), "a Starter runs no dispatcher");
        starter.Should().Contain(d => d.ImplementationType == typeof(StarterShutdownHook), "a Starter drains the runs it claimed directly (N21)");
        Hosted(RunHostRole.All).Should().NotContain(typeof(StarterShutdownHook));
        var invalid = () => new ServiceCollection().AddPrismAgents().UsePrismWorkflowHost(host => host.RunBackgroundServices((RunHostRole)8));
        invalid.Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>WP-4.1: the run graph of design 08, section 3.3.</summary>
[Trait("Category", "Component")]
public sealed class RunGraphTests
{
    [Fact]
    public async Task Continue_loops_through_the_turn_with_one_checkpoint_per_step_and_Finished_completes_the_instance()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        var instance = await Runs.InstanceAsync(rig, run);
        instance.Status.Should().Be(Prism.Workflows.Abstractions.InstanceStatus.Completed);
        instance.WorkflowName.Should().Be("agent.scripted");
        JsonSerializer.Deserialize<AgentRunOutcome>(instance.ResultJson!, RunEventJson.Options)!.Status.Should().Be(RunStatus.Completed);
        (await rig.Checkpoints.RetrieveIndexAsync(instance.InstanceId)).Count().Should().BeGreaterThanOrEqualTo(3, "each step ends at a checkpoint (STA-1)");
    }

    [Fact]
    public async Task A_failed_finish_dead_stops_the_instance_and_a_suspension_suspends_it()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var failed = await Runs.StartAsync(process, stepper, ScriptedAdvance.Finish(RunStatus.Failed, RunEndReason.ToolFailed));
        var suspended = await Runs.StartAsync(process, stepper, ScriptedAdvance.Suspend());

        (await Runs.EndedAsync(process.Host, failed)).Status.Should().Be(RunStatus.Failed);
        (await Runs.InstanceAsync(rig, failed)).Status.Should().Be(Prism.Workflows.Abstractions.InstanceStatus.DeadStopped);
        await Runs.StateAsync(process.Host, suspended, s => s.Status == RunStatus.Suspended);
        (await Runs.InstanceAsync(rig, suspended)).LeaseOwner.Should().BeNull("a suspended run holds nothing");
    }

    [Fact]
    public async Task The_context_and_every_checkpoint_hold_a_cursor_and_no_content()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        await Runs.EndedAsync(process.Host, run);
        var instance = await Runs.InstanceAsync(rig, run);

        var context = JsonElement.Parse(instance.ContextJson!);
        context.EnumerateObject().Select(p => p.Name).Should().Equal("cursor");
        context.GetProperty("cursor").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["run", "tenant", "step", "formatVersion"]);
        foreach (var checkpoint in await rig.Checkpoints.RetrieveIndexAsync(instance.InstanceId))
        {
            var json = (await rig.Checkpoints.RetrieveCheckpointAsync(instance.InstanceId, checkpoint)).GetRawText();
            json.Should().NotContain("done", "a checkpoint holds no output").And.NotContain("step 0", "nor the text of a delta");
            json.Length.Should().BeLessThan(20_000);
        }
    }

    [Fact]
    public void Classify_dead_stops_an_end_the_engine_wrote_and_retries_everything_else()
    {
        var graph = new AgentRunWorkflow("support", "v1", ["refund", "refund", "lookup"]);

        graph.Name.Should().Be("agent.support");
        graph.Tools.Should().Equal("lookup", "refund");
        graph.Classify(new Prism.Workflows.Abstractions.WorkflowFailure("turn", new Prism.Workflows.Abstractions.WorkflowDeadStopException("ended", "tool.failed"), 1, 1, new Dictionary<string, object?>()))
            .Should().Be(Prism.Workflows.Abstractions.FailureDisposition.DeadStop);
        graph.Classify(new Prism.Workflows.Abstractions.WorkflowFailure("turn", new InvalidOperationException("store"), 1, 1, new Dictionary<string, object?>()))
            .Should().Be(Prism.Workflows.Abstractions.FailureDisposition.Retry);
        graph.Classify(null!).Should().Be(Prism.Workflows.Abstractions.FailureDisposition.Retry);
        AgentRunWorkflow.AgentOf("agent.support").Should().Be("support");
        AgentRunWorkflow.AgentOf("invoice").Should().BeNull();
        AgentRunWorkflow.AgentOf("agent.").Should().BeNull();
        AgentRunWorkflow.RiskName(Tools.ToolRisk.StateChanging).Should().Be("state_changing");
    }
}
