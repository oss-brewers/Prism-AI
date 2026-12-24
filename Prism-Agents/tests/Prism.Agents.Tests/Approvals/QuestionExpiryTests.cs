using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>A question to the user with a time limit, on the in-process host (design 08, section 4.6; <c>Prism:Agents:Approvals:QuestionExpiry</c>):
/// the limit runs from the response that asked, the request and its event say when it ends, and when nobody answered in time the host answers
/// with "no answer was given in time", which the model reads as the call's result, audited as the system's. Without a limit a question waits.
/// And an escalation of an approval is a run event (<c>approval.escalated</c>) as well as an audit record (design 08, section 4.4).</summary>
[Trait("Category", "Component")]
public sealed class QuestionExpiryTests
{
    private static Task<Rig> AskingAsync(TimeSpan? limit) =>
        RigAsync([ScriptedSteps.ToolCall(RuntimeTools.AskUserName, new { question = "Which order?" }, "c1"), ScriptedSteps.Answer("I could not tell which order.")],
            a => a.AddTool(RuntimeTools.AskUser()), h => h.WithOptions(o => o.Approvals.QuestionExpiry = limit), runHost: true);

    [Fact]
    public async Task A_question_nobody_answers_in_time_is_answered_by_the_host_and_the_run_goes_on()
    {
        await using var rig = await AskingAsync(TimeSpan.FromHours(2));
        var asked = rig.Host.Time.GetUtcNow();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var parked = await rig.StatusAsync(handle, RunStatus.WaitingForInput);
        var request = parked.Pending.Single();
        request.ExpiresAt.Should().Be(asked + TimeSpan.FromHours(2), "the limit runs from the response that asked");

        rig.Host.Time.Advance(TimeSpan.FromHours(2));

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        var call = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single();
        (call.State, call.Result!.Value.GetString()).Should().Be((ToolCallState.Completed, "No answer was given in time."));
        var events = (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, false, Ct).CollectAsync()).Select(e => e.Event).ToList();
        events.OfType<InputRequestedEvent>().Single().ExpiresAt.Should().Be(request.ExpiresAt);
        events.OfType<InputReceivedEvent>().Single().AnsweredBy.Should().Be(InProcessApprovals.ExpiryDecider);
        (await rig.Host.AuditAsync()).Should().Contain(r => r.Action == AuditActions.ToolCall && r.TargetId == RuntimeTools.AskUserName
            && r.ActorKind == AuditActorKinds.System && r.ActorId == InProcessApprovals.ExpiryDecider);
    }

    [Fact]
    public async Task An_answer_given_in_time_is_the_result_and_the_limit_does_not_act_afterwards()
    {
        await using var rig = await AskingAsync(TimeSpan.FromHours(2));
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForInput)).Pending.Single();

        await handle.AnswerAsync(request.RequestId, System.Text.Json.JsonElement.Parse("\"42\""), "cust-1", Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Host.Time.Advance(TimeSpan.FromHours(3));

        (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single().Result!.Value.GetString().Should().Be("42");
    }

    [Fact]
    public async Task Without_a_limit_a_question_waits()
    {
        await using var rig = await AskingAsync(null);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForInput)).Pending.Single();
        request.ExpiresAt.Should().BeNull();

        rig.Host.Time.Advance(TimeSpan.FromDays(30));

        (await rig.StateAsync(handle, _ => true)).Status.Should().Be(RunStatus.WaitingForInput);
        await handle.CancelAsync(null, Ct);
    }

    [Fact]
    public void A_time_limit_that_is_not_positive_stops_the_host_with_its_key()
    {
        var errors = Configuration.ApprovalsOptionsValidator.Collect(new ApprovalsOptions { QuestionExpiry = TimeSpan.Zero }, "Prism:Agents:Approvals").ToList();

        errors.Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Approvals:QuestionExpiry");
        Configuration.ApprovalsOptionsValidator.Collect(new ApprovalsOptions { QuestionExpiry = TimeSpan.FromHours(1) }, "Prism:Agents:Approvals").Should().BeEmpty();
    }

    [Fact]
    public async Task An_escalation_is_a_run_event_that_names_who_may_now_decide_and_until_when()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)).EscalateTo("user:boss")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single();

        rig.Host.Time.Advance(TimeSpan.FromHours(1));

        // The event is emitted off the timer's thread: read the run's events until it comes.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        ApprovalEscalatedEvent? escalated = null;
        await foreach (var e in rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, true, patience.Token))
        {
            if (e.Event is ApprovalEscalatedEvent found)
            {
                escalated = found;
                break;
            }
        }

        escalated.Should().NotBeNull();
        (escalated!.RequestId, escalated.Step).Should().Be((request.RequestId, 0));
        escalated.EscalatedTo.Should().BeEquivalentTo(["user:lead", "user:boss"]);
        escalated.ExpiresAt.Should().Be(request.Approval!.ExpiresAt + TimeSpan.FromHours(1), "the window is extended once");
        (await rig.Host.AuditAsync()).Should().Contain(r => r.Action == AuditActions.ApprovalEscalated && r.TargetId == request.RequestId);
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:boss"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
    }
}
