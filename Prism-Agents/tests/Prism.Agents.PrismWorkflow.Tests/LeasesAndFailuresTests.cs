using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Dispatch;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.4: suspension (design 08, sections 3.3 and 3.5).</summary>
[Trait("Category", "Component")]
public sealed class SuspendResumeTests
{
    [Fact]
    public async Task Suspend_at_a_step_boundary_then_resume_continues()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        await stepper.WaitForAdvancesAsync(run, 1, Runs.Ct).WaitAsync(Runs.Patience, Runs.Ct);

        await process.Host.SuspendAsync(Runs.Tenant, run, "operator", Runs.Ct);
        stepper.Advances(run).Should().ContainSingle();
        release.SetResult();
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.Suspended);
        (await Runs.InstanceAsync(rig, run)).LeaseOwner.Should().BeNull("a suspended run holds nothing");
        await process.Host.ResumeAsync(Runs.Tenant, run, "back", Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 1, 2);
        stepper.Advances(run)[0].StopRequested.Should().BeFalse();
    }

    [Fact]
    public async Task A_suspension_asked_and_withdrawn_before_the_boundary_changes_nothing_and_a_parked_run_is_suspended_at_once()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Finish());
        var parked = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await stepper.WaitForAdvancesAsync(run, 1, Runs.Ct).WaitAsync(Runs.Patience, Runs.Ct);

        await process.Host.SuspendAsync(Runs.Tenant, run, null, Runs.Ct);
        await process.Host.ResumeAsync(Runs.Tenant, run, null, Runs.Ct);
        release.SetResult();
        await Runs.StateAsync(process.Host, parked, s => s.Status == RunStatus.WaitingForApproval);
        await process.Host.SuspendAsync(Runs.Tenant, parked, null, Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        (await Runs.StateAsync(process.Host, parked, s => s.Status == RunStatus.Suspended)).Pending.Select(p => p.RequestId).Should().Equal("r1");
    }

    [Fact]
    public async Task Cancel_while_suspended_ends_the_run()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Suspend(), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.Suspended);

        await process.Host.CancelAsync(Runs.Tenant, run, "no longer needed", Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Cancelled);
        stepper.Advances(run).Should().ContainSingle();
        (await process.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct))!.EndReason.Should().Be(RunEndReason.Cancelled);
        var resume = async () => await process.Host.ResumeAsync(Runs.Tenant, run, null, Runs.Ct);
        (await resume.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotSuspended);
    }
}

/// <summary>WP-4.4: one level of retry (STA-15; ADR-014).</summary>
[Trait("Category", "Component")]
public sealed class RetryLevelTests
{
    [Fact]
    public async Task A_retryable_failure_is_retried_by_the_host_and_not_by_the_step()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var failure = new RunHostRetryableException(AgentErrorCatalogue.Create(AgentErrorCodes.HostLost, "the store could not be reached"));
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Throw(failure), ScriptedAdvance.Finish());

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 0);
        (await Runs.InstanceAsync(rig, run)).AttemptCount.Should().Be(1, "the host's retry is an attempt of the instance");
    }

    [Fact]
    public async Task Attempts_stop_at_the_maximum_and_the_run_ends_with_the_failure()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper, o => o.Services += s => s.Configure<PrismWorkflowRunHostOptions>(h => h.MaxAttempts = 2));
        var failure = new InvalidOperationException("still broken");
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Throw(failure), ScriptedAdvance.Throw(failure), ScriptedAdvance.Throw(failure));

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Failed);
        stepper.Advances(run).Should().HaveCount(2, "the instance is attempted MaxAttempts times");
        var record = await Runs.UntilAsync(() => process.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.IsTerminal);
        record!.EndReason.Should().Be(RunEndReason.HostFailed);
        record.Error!.Code.Should().Be(AgentErrorCodes.HostRetriesExhausted);
    }

    [Fact]
    public async Task A_failure_another_attempt_cannot_cure_ends_the_run_at_once()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Throw(new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.CheckpointCorrupt, "unreadable"))),
            ScriptedAdvance.Finish());

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Failed);
        stepper.Advances(run).Should().ContainSingle("it is classified once, in the turn");
        var events = await Runs.EventsAsync(process.Host, run);
        events.Select(e => e.Event).OfType<Events.RunEndedEvent>().Should().ContainSingle().Which.Error!.Code.Should().Be(AgentErrorCodes.CheckpointCorrupt);
    }
}

/// <summary>WP-4.4: shutdown, leases and two processes (design 08, section 3.8; STA-2, STA-7, NFR-SCL-1, NFR-SCL-2).</summary>
[Trait("Category", "Component")]
public sealed class ShutdownAndLeaseTests
{
    [Fact]
    public async Task A_graceful_stop_lets_the_step_commit_and_a_restarted_process_resumes_the_run()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await rig.StartProcessAsync("a", stepper, o => o.DrainGrace = TimeSpan.FromSeconds(20));
        var run = await Runs.StartAsync(first, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        await stepper.WaitForAdvancesAsync(run, 1, Runs.Ct).WaitAsync(Runs.Patience, Runs.Ct);

        var stopping = first.StopAsync();
        await Task.Delay(100, Runs.Ct);
        release.SetResult();
        await stopping.WaitAsync(Runs.Patience, Runs.Ct);
        var parked = await Runs.InstanceAsync(rig, run);
        var second = await rig.StartProcessAsync("b", stepper);

        parked.LeaseOwner.Should().BeNull("a run that yielded holds nothing");
        (await Runs.EndedAsync(second.Host, run)).Status.Should().Be(RunStatus.Completed);
        var advances = stepper.Advances(run);
        advances.Select(a => a.Cursor.Step).Should().Equal(0, 1, 2);
        advances[0].HostInstance.Should().Be("a");
        advances.Skip(1).Should().OnlyContain(a => a.HostInstance == "b", "the step in flight committed on the first process, and the second took the next");
    }

    [Fact]
    public async Task A_holder_that_dies_is_superseded_when_its_lease_expires_and_the_new_holder_continues()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartProcessAsync("a", stepper, o => o.LeaseSeconds = 2);
        var second = await rig.StartProcessAsync("b", stepper, o => o.LeaseSeconds = 2);
        var run = await Runs.StartAsync(first, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Hold(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)),
            ScriptedAdvance.Finish());
        await stepper.WaitForAdvancesAsync(run, 2, Runs.Ct).WaitAsync(Runs.Patience, Runs.Ct);

        first.Kill();

        (await Runs.EndedAsync(second.Host, run)).Status.Should().Be(RunStatus.Completed);
        var advances = stepper.Advances(run);
        advances.Count(a => a.Cursor.Step == 0).Should().Be(1, "no committed step runs twice");
        advances[^1].HostInstance.Should().Be("b");
    }

    [Fact]
    public async Task Two_processes_share_runs_and_each_run_executes_on_one_at_a_time()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartProcessAsync("a", stepper);
        var second = await rig.StartProcessAsync("b", stepper);
        var runs = new List<RunId>();
        for (var i = 0; i < 6; i++)
        {
            var run = new RunId(Guid.NewGuid().ToString("N"));
            stepper.Script(run, ScriptedAdvance.Continue(), ScriptedAdvance.Wait("r1"), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
            await Admission.CreateAsync(first.Services.GetRequiredService<IRunStore>(), Runs.Tenant, run, "scripted", "1", Runs.Ct);
            await (i % 2 == 0 ? first : second).Host.StartAsync(new RunHostStartRequest(run, Runs.Tenant, "scripted", "1", null, RunStartMode.Interactive, null), Runs.Ct);
            runs.Add(run);
        }

        foreach (var run in runs)
        {
            await Runs.StateAsync(first.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        }

        await first.StopAsync();
        foreach (var run in runs)
        {
            await second.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        }

        foreach (var run in runs)
        {
            (await Runs.EndedAsync(second.Host, run)).Status.Should().Be(RunStatus.Completed);
            var advances = stepper.Advances(run);
            advances.Select(a => a.Cursor.Step).Should().Equal(0, 1, 1, 2);
            advances.Skip(2).Should().OnlyContain(a => a.HostInstance == "b", "stopping one process moves its runs to the other");
        }

        runs.SelectMany(stepper.Advances).Take(12).Select(a => a.HostInstance).Distinct().Should().HaveCount(2, "both processes executed runs");
    }

    [Fact]
    public async Task A_waiting_run_holds_no_lease_thread_or_connection_and_resumes_on_its_answer()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);

        var instance = await Runs.InstanceAsync(rig, run);
        instance.LeaseOwner.Should().BeNull();
        instance.LeaseExpiresAt.Should().BeNull();
        process.Services.GetRequiredService<DispatcherService>().RunningCount.Should().Be(0, "no runner holds the parked run");
        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
    }
}

/// <summary>WP-4.5: agent versions on the host (design 08, section 3.9; STA-16).</summary>
[Trait("Category", "Component")]
public sealed class AgentVersionTests
{
    private static Action<WorkflowProcessOptions> Agent(string instructions, string? second = null, TimeSpan? grace = null) => o =>
    {
        o.Workflow = null;
        o.AgentsBuilder = agents =>
        {
            agents.AddAgent("support", a => a.WithInstructions(instructions).UseModel("scripted/helper"));
            if (second is not null)
            {
                agents.AddAgent("support", a => a.WithInstructions(second).UseModel("scripted/helper"));
            }
        };
        o.Services += s => s.AddSingleton(Substitute.For<Prism.Gateway.IModelGateway>());
        o.Services += s => s.Configure<PrismWorkflowRunHostOptions>(h =>
        {
            h.MaxAttempts = 20;
            h.VersionGrace = grace ?? TimeSpan.FromMinutes(15);
            h.VersionReportInterval = grace is { } g ? g / 4 : TimeSpan.FromMinutes(5);
        });
    };

    private static async Task<(RunId Run, AgentDescriptor Version)> StartAsync(WorkflowHostProcess process, ScriptedRunStepper stepper, string instructions, params ScriptedAdvance[] script)
    {
        var catalog = process.Services.GetRequiredService<IAgentCatalog>();
        var version = catalog.Registered.Single(a => a.Definition.Instructions == instructions);
        var run = new RunId(Guid.NewGuid().ToString("N"));
        stepper.Script(run, script);
        var at = TimeProvider.System.GetUtcNow();
        await process.Services.GetRequiredService<IRunStore>().CreateAsync(Runs.Tenant, new NewRun
        {
            Id = run,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
            AgentName = "support",
            AgentVersion = version.Version,
            ConfigHash = version.ConfigHash,
            RequestHash = "request",
            Limits = RunLimits.Default,
            CreatedAt = at,
        }, Runs.Ct);
        await process.Host.StartAsync(new RunHostStartRequest(run, Runs.Tenant, "support", version.Version, null, RunStartMode.Interactive, null), Runs.Ct);
        return (run, version);
    }

    [Fact]
    public async Task The_version_recorded_with_the_instance_is_the_definitions_and_a_run_resumes_on_it_after_a_newer_one_is_added()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartProcessAsync("a", stepper, Agent("Help with orders."));
        var (run, version) = await StartAsync(first, stepper, "Help with orders.", ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await Runs.StateAsync(first.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await first.StopAsync();
        var second = await rig.StartProcessAsync("b", stepper, Agent("Help with orders.", "Help with orders, politely."));

        await second.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);

        (await Runs.EndedAsync(second.Host, run)).Status.Should().Be(RunStatus.Completed);
        var instance = await Runs.InstanceAsync(rig, run);
        instance.WorkflowName.Should().Be("agent.support");
        instance.WorkflowVersion.Should().Be(version.Version, "an instance is bound to the version it started with");
        second.Services.GetRequiredService<IAgentCatalog>().Registered.Select(a => a.Version).Should().Contain(instance.WorkflowVersion).And.HaveCount(2);
    }

    [Fact]
    public async Task Within_the_grace_period_an_unregistered_version_still_resumes()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var old = await rig.StartProcessAsync("old", stepper, Agent("Help with orders."));
        var (run, version) = await StartAsync(old, stepper, "Help with orders.", ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await Runs.StateAsync(old.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await old.StopAsync();
        var newer = await rig.StartProcessAsync("new", stepper, Agent("Help with orders, politely."));

        await newer.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        var rescheduled = await Runs.UntilAsync(() => Runs.InstanceAsync(rig, run), i => i.TerminalReason?.Contains("AgentVersionElsewhereException", StringComparison.Ordinal) == true);
        rescheduled.Status.Should().NotBe(InstanceStatus.DeadStopped, "the version is held by a process that reported it within the grace");
        rescheduled.AttemptCount.Should().Be(0, "a claim given back for a version held elsewhere uses up no attempt (WP-9.3)");
        var restarted = await rig.StartProcessAsync("old-2", stepper, Agent("Help with orders."));

        (await Runs.EndedAsync(newer.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run)[^1].HostInstance.Should().Be("old-2", "the run resumed on a process that holds its version");
        (await Runs.InstanceAsync(rig, run)).WorkflowVersion.Should().Be(version.Version);
    }

    [Fact]
    public async Task Past_the_grace_period_the_run_ends_with_AgentVersionUnavailable()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var grace = TimeSpan.FromMilliseconds(400);
        var old = await rig.StartProcessAsync("old", stepper, Agent("Help with orders.", grace: grace));
        var (run, _) = await StartAsync(old, stepper, "Help with orders.", ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await Runs.StateAsync(old.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await old.StopAsync();
        var newer = await rig.StartProcessAsync("new", stepper, Agent("Help with orders, politely.", grace: grace));
        await Task.Delay(grace * 3, Runs.Ct);

        await newer.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);

        (await Runs.EndedAsync(newer.Host, run)).Status.Should().Be(RunStatus.Failed);
        (await Runs.InstanceAsync(rig, run)).TerminalReason.Should().Be("WorkflowVersionUnavailable");
        var record = await Runs.UntilAsync(() => newer.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.IsTerminal);
        record!.EndReason.Should().Be(RunEndReason.AgentVersionUnavailable);
        stepper.Advances(run).Should().ContainSingle("a run is never resumed under another version");
    }
}
