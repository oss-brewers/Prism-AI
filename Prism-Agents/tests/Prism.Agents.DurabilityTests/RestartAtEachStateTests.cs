using System.Text.Json;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;

namespace Prism.Agents.DurabilityTests;

/// <summary><c>TCK-RUNHOST</c>'s durable cases of plan 05, WP-4.13: a run survives a restart of every process of the host at each state, and a
/// waiting run resumes after one (STA-2, STA-3, STA-7). Every process is stopped and new ones are started over the same stores: a run that was
/// pending is claimed by the new process; one between two steps resumes at the next and runs no committed step again; one waiting for an
/// approval or an answer holds nothing, and resumes when it is answered through the new process; a suspended one resumes when it is resumed.
/// On the in-memory stores in <see cref="InMemoryRestartAtEachStateTests"/>, on PostgreSQL in <see cref="PostgreSqlRestartAtEachStateTests"/>.</summary>
public abstract class RestartAtEachStateCases
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract Task<DurableBackend> BackendAsync();

    [Fact]
    public async Task A_pending_run_is_claimed_by_the_process_started_after_a_restart()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var starter = await rig.StartAsync("starter", host.Process(stepper, more: o => o.Role = RunHostRole.Starter));
        var run = await ScriptedHost.StartAsync(starter, stepper, Ct, ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        (await starter.Host.GetStateAsync(ScriptedHost.Tenant, run, Ct))!.Status.Should().Be(RunStatus.Pending, "no process executes runs yet");

        await starter.StopAsync();
        var worker = await rig.StartAsync("worker", host.Process(stepper));

        (await ScriptedHost.EndedAsync(worker.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 1);
    }

    [Fact]
    public async Task A_run_between_two_steps_resumes_at_the_next_and_runs_no_committed_step_again()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await rig.StartAsync("a", host.Process(stepper, more: o => o.DrainGrace = TimeSpan.FromSeconds(20)));
        var run = await ScriptedHost.StartAsync(first, stepper, Ct, ScriptedAdvance.Hold(release), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        await stepper.WaitForAdvancesAsync(run, 1, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var stopping = first.StopAsync();
        await Task.Delay(100, Ct);
        release.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var second = await rig.StartAsync("b", host.Process(stepper));

        (await ScriptedHost.EndedAsync(second.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 1, 2);
        stepper.Advances(run).Skip(1).Should().OnlyContain(a => a.HostInstance == "b");
    }

    [Fact]
    public async Task A_run_waiting_for_an_approval_resumes_after_a_restart_when_it_is_decided()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartAsync("a", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(first, stepper, Ct, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(first.Host, run, s => s.Status == RunStatus.WaitingForApproval, Ct);

        await first.StopAsync();
        var second = await rig.StartAsync("b", host.Process(stepper));
        var parked = await second.Host.GetStateAsync(ScriptedHost.Tenant, run, Ct);
        await second.Host.AnswerAsync(ScriptedHost.Tenant, run, new RequestAnswer("r1", ApprovalOutcome.Approve("lead"), null, "lead", DateTimeOffset.UtcNow), Ct);

        parked!.Pending.Select(p => p.RequestId).Should().Equal("r1");
        (await ScriptedHost.EndedAsync(second.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Should().HaveCount(2);
        stepper.Advances(run)[1].Answers.Should().ContainSingle(a => a.RequestId == "r1");
    }

    [Fact]
    public async Task A_run_waiting_for_an_answer_resumes_after_a_restart_when_it_is_answered()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartAsync("a", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(first, stepper, Ct, ScriptedAdvance.WaitFor(new PendingRequest("q1", PendingRequestKind.Input) { Question = "Which order?" }),
            ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(first.Host, run, s => s.Status == RunStatus.WaitingForInput, Ct);

        await first.StopAsync();
        var second = await rig.StartAsync("b", host.Process(stepper));
        await second.Host.AnswerAsync(ScriptedHost.Tenant, run, new RequestAnswer("q1", null, JsonElement.Parse("\"42\""), "cust-1", DateTimeOffset.UtcNow), Ct);

        (await ScriptedHost.EndedAsync(second.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Should().HaveCount(2);
        stepper.Advances(run)[1].Answers.Should().ContainSingle(a => a.RequestId == "q1");
    }

    [Fact]
    public async Task A_suspended_run_resumes_after_a_restart_when_it_is_resumed()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartAsync("a", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(first, stepper, Ct, ScriptedAdvance.Suspend(), ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(first.Host, run, s => s.Status == RunStatus.Suspended, Ct);

        await first.StopAsync();
        var second = await rig.StartAsync("b", host.Process(stepper));
        await second.Host.ResumeAsync(ScriptedHost.Tenant, run, "back", Ct);

        (await ScriptedHost.EndedAsync(second.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Select(a => a.Cursor.Step).Should().Equal(0, 0);
    }
}

/// <summary>A restart at each state, on the in-memory stores shared by the processes of one test process.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryRestartAtEachStateTests : RestartAtEachStateCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary>A restart at each state, on PostgreSQL.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlRestartAtEachStateTests(PostgresServer server) : RestartAtEachStateCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}
