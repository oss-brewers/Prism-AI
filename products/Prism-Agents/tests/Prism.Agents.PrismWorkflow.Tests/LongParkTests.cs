using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using Prism.Workflows.Persistence;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.4 and WP-4.7, <c>LongParkTests</c> (design 08, sections 3.8 and 4.2; STA-3, HIL-3; exit criterion 3 of phase 4): a run that waits
/// for a person holds no lease, no runner and no slot, and after a simulated week it resumes on its answer. The week is a jump of the wall clock
/// that every part of the host reads, Prism AI Workflow's dispatcher, leases, approval store and expiry sweeper included, while their timers keep
/// firing in real time: a fake clock that stood still would stop the dispatcher, which polls on the host's clock (STATUS.md, section 4). The
/// run's active time is measured on the monotonic timestamp, so the week of waiting is not counted against <c>MaxActiveTime</c>.</summary>
[Trait("Category", "Component")]
public sealed class LongParkTests
{
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    [Fact]
    public async Task A_run_parked_for_a_week_holds_nothing_and_resumes_on_its_answer()
    {
        var clock = new JumpingClock();
        await using var rig = await RigAsync(clock, TimeSpan.FromDays(8));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var parked = await InstanceUntilAsync(rig, handle.Id, i => i.Status == InstanceStatus.AwaitingApproval);
        parked.LeaseOwner.Should().BeNull("a run that waits for a person holds no lease");
        Dispatcher(rig).RunningCount.Should().Be(0, "no runner holds the parked run");

        clock.Jump(Week);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Runs.Ct); // real time: the dispatcher's polls and the expiry sweeper run on the new clock
        var waited = await InstanceUntilAsync(rig, handle.Id, i => i.Status == InstanceStatus.AwaitingApproval);
        (waited.LeaseOwner, Dispatcher(rig).RunningCount).Should().Be(((string?)null, 0), "a week later the run still holds nothing");
        (await rig.Host.GetStateAsync(Runs.Tenant, handle.Id, Runs.Ct))!.Status.Should().Be(RunStatus.WaitingForApproval, "the approval's eight days are not over");

        await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);

        var result = await rig.ResultAsync(handle);
        result.Status.Should().Be(RunStatus.Completed);
        result.Output.Should().Be("Refunded after a week.");
        rig.Refund.Calls.Should().ContainSingle("the approved call ran once, a week after it was asked for");
        result.ActiveTime.Should().BeLessThan(TimeSpan.FromMinutes(5), "the week of waiting is not active time");
        var call = await rig.CallAsync(handle.Id, "c1");
        (call.CompletedAt!.Value - call.StartedAt!.Value).Should().BeLessThan(TimeSpan.FromMinutes(5));
        call.StartedAt!.Value.Should().BeOnOrAfter(parked.UpdatedAt + Week, "the call ran on the clock of a week later");
    }

    [Fact]
    public async Task An_approval_whose_time_ran_out_during_the_week_is_expired_by_the_sweeper_and_the_run_goes_on()
    {
        var clock = new JumpingClock();
        await using var rig = await RigAsync(clock, TimeSpan.FromDays(3));
        var handle = await rig.StartRunAsync();
        await rig.ParkedAsync(handle.Id);

        clock.Jump(Week);

        var result = await rig.ResultAsync(handle);
        result.Status.Should().Be(RunStatus.Completed, "an expiry that rejects is a result the model reads, and the run goes on");
        rig.Refund.Calls.Should().BeEmpty();
        (await rig.CallAsync(handle.Id, "c1")).Decision.Should().Be(ToolDecisionKind.Expired);
    }

    private static Task<AgentRig> RigAsync(JumpingClock clock, TimeSpan expiry)
    {
        // One process, whose instance store reads the same clock as the rest of the host, so that a lease and its expiry are judged alike.
        var instances = new InMemoryInstanceStore(clock);
        return AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded after a week.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(expiry)),
            o =>
            {
                o.Agents += a => a.Approvals.DefaultExpiry = TimeSpan.FromDays(30);
                o.Services += s =>
                {
                    s.AddSingleton<TimeProvider>(clock);
                    s.AddSingleton<IInstanceStore>(instances);
                    s.AddSingleton(instances);
                };
            });
    }

    private static DispatcherService Dispatcher(AgentRig rig) => rig.Process.Services.GetRequiredService<DispatcherService>();

    private static async Task<WorkflowInstance> InstanceUntilAsync(AgentRig rig, RunId run, Func<WorkflowInstance, bool> until) =>
        (await Runs.UntilAsync(async () =>
        {
            using var scope = TenantScope.Begin(Runs.Tenant.Value);
            return await rig.Process.Services.GetRequiredService<IInstanceStore>().FindByIdempotencyKeyAsync(Runs.Tenant.Value, run.ToString(), Runs.Ct);
        }, i => i is not null && until(i)))!;

    /// <summary>The system's clock, whose wall time can be moved forward at once; its timers and its timestamp are the system's, so whatever polls
    /// keeps polling in real time and reads the moved wall time.</summary>
    private sealed class JumpingClock : TimeProvider
    {
        private long _offset;

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _offset));

        public void Jump(TimeSpan by) => Interlocked.Add(ref _offset, by.Ticks);
    }
}
