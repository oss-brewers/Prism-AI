using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Definition;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Orchestration.Delegations;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>STA-16 after a handoff (design 04, sections 2.2 and 10.3; WP-7.3): the commit of the step that hands the conversation over pins the
/// target's version on the run's record (<see cref="RunRecord.ActiveAgentVersion"/>), and the run keeps it, however many times it is entered,
/// when a newer version of the target is registered.</summary>
[Trait("Category", "Component")]
public sealed class HandoffVersionPinTests
{
    [Fact]
    public async Task A_handoff_target_keeps_its_version_across_a_resume_after_a_newer_version_is_registered()
    {
        var source = new DictionarySource()
            .Add(Definition.Agents.Support().WithVersion("1").HandOffTo("billing").Build())
            .Add(Billing("1", "You handle billing, version one."));
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", Handoff("h1"))
            .WithModel("billing", ScriptedSteps.Answer("unused: the step stopped"), ScriptedSteps.Answer("I refunded it."))
            .WithServices(s => s.AddSingleton<IAgentDefinitionSource>(source))
            .Idle()
            .BuildAsync(Ct);
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);
        var journal = host.Services.GetRequiredService<IStepJournal>();
        var runs = host.Services.GetRequiredService<IRunStore>();

        var handedOver = await Stepper(host, journal).AdvanceAsync(cursor, new TestSegment(), Ct);
        var pinned = await runs.GetAsync(cursor.Tenant, cursor.Run, Ct);
        (pinned!.ActiveAgent, pinned.ActiveAgentVersion).Should().Be(("billing", "1"), "the handoff's commit pins the version the target had");

        source.Add(Billing("2", "You handle billing, version two."));
        (await host.Services.GetRequiredService<IAgentCatalog>().FindAsync("billing", null, cursor.Tenant, Ct))!.Version.Should().Be("2");
        var next = handedOver.Should().BeOfType<StepOutcome.Continue>().Subject.Next;
        var crashing = new RecordingJournal(journal) { CrashBefore = "T1" };
        var stop = async () => await Stepper(host, crashing).AdvanceAsync(next, new TestSegment(), Ct);
        await stop.Should().ThrowAsync<SimulatedCrashException>();
        var resumed = await Stepper(host, journal).AdvanceAsync(next, new TestSegment("instance-2"), Ct);

        Completion(resumed).Output.Should().Be("I refunded it.");
        host.Model("billing").Requests.Should().HaveCount(2).And.OnlyContain(r => r.Options!.Instructions!.Contains("version one") && !r.Options.Instructions.Contains("version two"),
            "both segments of the target's step ran at the pinned version, after a newer one was registered");
        var ended = await runs.GetAsync(cursor.Tenant, cursor.Run, Ct);
        (ended!.ActiveAgent, ended.ActiveAgentVersion, ended.Status).Should().Be(("billing", "1", RunStatus.Completed));
    }

    [Fact]
    public async Task A_run_whose_pinned_target_version_is_gone_ends_with_AgentVersionUnavailable()
    {
        var source = new DictionarySource()
            .Add(Definition.Agents.Support().WithVersion("1").HandOffTo("billing").Build())
            .Add(Billing("1", "You handle billing, version one."));
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", Handoff("h1"))
            .WithModel("billing", ScriptedSteps.Answer("unused"))
            .WithServices(s => s.AddSingleton<IAgentDefinitionSource>(source))
            .Idle()
            .BuildAsync(Ct);
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);
        var journal = host.Services.GetRequiredService<IStepJournal>();
        var handedOver = await Stepper(host, journal).AdvanceAsync(cursor, new TestSegment(), Ct);
        source.Add(Billing("2", "You handle billing, version two."));
        source.Remove("billing", "1");
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(cursor.Tenant, cursor.Run, Ct);

        // The catalogue of a process that has not resolved the pinned version: what a host started after the version was removed holds.
        await using var fresh = await AgentTestHost.Create().WithModel("helper").WithModel("billing").WithServices(s => s.AddSingleton<IAgentDefinitionSource>(source)).Idle().BuildAsync(Ct);
        var resolution = await new RunAgentResolver(fresh.Services.GetRequiredService<IAgentCatalog>()).ResolveAsync(run!, Ct);

        handedOver.Should().BeOfType<StepOutcome.Continue>();
        (resolution.Agent, resolution.EndReason).Should().Be(((AgentDescriptor?)null, RunEndReason.AgentVersionUnavailable), "the run is not migrated to the target's version 2");
        resolution.Error!.Message.Should().Contain("'1'").And.Contain("'billing'");
    }

    private static AgentDefinition Billing(string version, string instructions) =>
        new AgentBuilder("billing").WithDescription("handles invoices and refunds.").WithInstructions(instructions).UseModel("scripted/billing").WithVersion(version).Build();

    private static RunStepper Stepper(AgentTestHost host, IStepJournal journal) =>
        new(host.Services, journal, host.Services.GetRequiredService<ISessionStore>(), host.Services.GetRequiredService<ITenantStore>(),
            host.Services.GetRequiredService<IAgentCatalog>(), host.Time);
}
