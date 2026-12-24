using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Orchestration.Delegations;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.2: delegation (design 04, section 10.2; ORC-2). An agent calls another as the tool <c>delegate_to_&lt;agent&gt;</c>, through the
/// tool pipeline: the call starts a child run of the agent, under the tree's budget, inside the caller's step, and the child's answer is the
/// call's result. A failed child is a failed result with its reason; the child sees the task and not the caller's history; a step entered again
/// finds the child it started; an approval inside the child parks both runs and resumes both.</summary>
[Trait("Category", "Component")]
public sealed class DelegationTests
{
    [Fact]
    public async Task The_parent_receives_the_childs_result()
    {
        await using var rig = await TeamAsync([Delegate("d1"), ScriptedSteps.Answer("It left the depot on Monday."), ScriptedSteps.Answer("It shipped on Monday.")],
            a => a.DelegateTo("researcher", "Finds and summarises sources for a question."));
        var cursor = await rig.Rig.StartAsync();
        var segment = new TestSegment();

        Completion((await rig.Rig.RunAsync(cursor, segment)).Last()).Output.Should().Be("It shipped on Monday.");

        (await rig.Rig.ResultTextAsync(cursor, "d1")).Should().Contain("It left the depot on Monday.", "the child's answer is the call's result");
        var tree = await rig.Rig.TreeAsync(cursor);
        tree.Should().HaveCount(2);
        (tree[1].AgentName, tree[1].ParentCallId, tree[1].Status, tree[1].Output).Should().Be(("researcher", "d1", RunStatus.Completed, "It left the depot on Monday."));
        var call = (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Tool, call.State, call.Risk).Should().Be(("delegate_to_researcher", ToolCallState.Completed, ToolRisk.StateChanging),
            "the call passed the pipeline, with the risk class of the most dangerous tool the delegate has");
        var started = segment.Of<DelegationStartedEvent>().Should().ContainSingle().Subject;
        (started.Run, started.ChildRun, started.ChildAgent, started.CallId, started.Agent).Should().Be((cursor.Run, tree[1].Id, "researcher", "d1", "support"));
        var completed = segment.Of<DelegationCompletedEvent>().Should().ContainSingle().Subject;
        (completed.ChildRun, completed.Status, completed.Reason).Should().Be((tree[1].Id, RunStatus.Completed, RunEndReason.Completed));
        segment.Stored.Should().ContainInOrder("tool.started", "delegation.started", "run.started", "run.completed", "delegation.completed", "tool.completed");
    }

    [Fact]
    public async Task Two_delegations_in_one_response_run_side_by_side_when_safe()
    {
        var inFlight = 0;
        var most = 0;
        var together = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var meet = AIFunctionFactory.Create(async () =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            if (now >= 2)
            {
                together.TrySetResult();
            }

            // Each child's call waits until the other child's runs too; were the delegations run one at a time, the first would wait here until
            // the test gave up.
            await together.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Interlocked.Decrement(ref inFlight);
            return "met";
        }, "meet", "Meets the other researcher.");
        // The children answer from a model of their own: each asks it for its call of meet before either can ask again, since each call waits for
        // the other.
        await using var rig = await TeamAsync(
            [ScriptedSteps.ToolCalls(("delegate_to_researcher", new { task = "Find A." }, "d1"), ("delegate_to_researcher", new { task = "Find B." }, "d2")), ScriptedSteps.Answer("Both found.")],
            a => a.DelegateTo(new DelegateBinding { Agent = "researcher", Description = "Finds sources.", Risk = ToolRisk.ReadOnly })
                .WithLimits(l => l with { MaxParallelToolCalls = 2, MaxTokens = 10_000 }),
            researcher: a => a.UseModel("scripted/research").WithParameters(p => p with { MaxOutputTokens = 50 })
                .AddTool(meet, ToolRisk.ReadOnly, o => o.Retry = Tools.ToolRetryPolicy.None).WithLimits(l => l with { MaxTokens = 2_000 }),
            host: h => h.WithTool(meet).WithModel("research", ScriptedSteps.ToolCall("meet", null, "m1"), ScriptedSteps.ToolCall("meet", null, "m1"),
                ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Found.")));
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Output.Should().Be("Both found.");

        most.Should().Be(2, "the two children ran at once");
        (await rig.Rig.TreeAsync(cursor)).Skip(1).Should().HaveCount(2).And.OnlyContain(r => r.Status == RunStatus.Completed && r.Output == "Found.");
    }

    [Fact]
    public async Task A_failed_child_is_a_failed_result_with_the_reason()
    {
        await using var rig = await TeamAsync(
            [Delegate("d1").WithUsage(100, 10), ScriptedSteps.ToolCall("lookup_sources", null, "l1").WithUsage(2_000, 1_000), ScriptedSteps.Answer("The researcher ran out.")],
            a => a.DelegateTo("researcher", "Finds sources.").WithLimits(l => l with { MaxTokens = 10_000 }),
            researcher: a => a.WithLimits(l => l with { MaxTokens = 3_000 }));
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Status.Should().Be(RunStatus.Completed, "the parent goes on");

        var call = (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.RunTokenBudget));
        (await rig.Rig.ResultTextAsync(cursor, "d1")).Should().Contain("did not complete").And.Contain(AgentErrorCodes.RunTokenBudget);
    }

    [Fact]
    public async Task A_refused_delegation_is_a_failed_result_the_model_reads()
    {
        await using var rig = await TeamAsync([Delegate("d1"), ScriptedSteps.Answer("I will do it myself.")],
            a => a.DelegateTo("researcher", "Finds sources.").WithLimits(l => l with { MaxAgents = 1 }));
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Status.Should().Be(RunStatus.Completed);

        (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single().ErrorCode.Should().Be(AgentErrorCodes.RunAgentLimit);
        (await rig.Rig.ResultTextAsync(cursor, "d1")).Should().Contain("MaxAgents");
        (await rig.Rig.TreeAsync(cursor)).Should().ContainSingle("a refused child writes nothing");
    }

    [Fact]
    public async Task The_child_sees_the_task_and_not_the_parents_history()
    {
        await using var rig = await TeamAsync([Delegate("d1", "Find the history of order 42."), ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Done.")],
            a => a.DelegateTo("researcher", "Finds sources."));
        var cursor = await rig.Rig.StartAsync("My card is 4111 1111 1111 1111; where is order 42?");

        await rig.Rig.RunAsync(cursor);

        var child = rig.Rig.Model.Requests[1];
        child.Options!.Instructions.Should().Contain("You find sources.");
        child.Messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text).Should().Equal("Find the history of order 42.");
        child.Messages.Should().NotContain(m => m.Text.Contains("4111", StringComparison.Ordinal), "the parent's history stays the parent's");
        var tree = await rig.Rig.TreeAsync(cursor);
        tree[1].Session.Should().NotBe(tree[0].Session, "the child's session is its own");
    }

    [Fact]
    public async Task A_delegate_that_asks_for_the_conversation_is_given_its_text()
    {
        await using var rig = await TeamAsync([Delegate("d1", "Find it."), ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Done.")],
            a => a.DelegateTo(new DelegateBinding { Agent = "researcher", Description = "Finds sources.", PassConversation = true }));
        var cursor = await rig.Rig.StartAsync("Where is order 42?");

        await rig.Rig.RunAsync(cursor);

        rig.Rig.Model.Requests[1].Messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text).Should().Equal("Where is order 42?", "Find it.");
        rig.Rig.Model.Requests[1].Messages.SelectMany(m => m.Contents).Should().NotContain(c => c is FunctionCallContent, "the caller's tool calls stay its own");
    }

    [Fact]
    public async Task A_replayed_parent_step_does_not_start_a_second_child()
    {
        await using var rig = await TeamAsync([Delegate("d1"), ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Done.")],
            a => a.DelegateTo(new DelegateBinding { Agent = "researcher", Description = "Finds sources.", Risk = ToolRisk.StateChanging }));
        var cursor = await rig.Rig.StartAsync();
        var crashing = new RecordingJournal(rig.Rig.Journal) { CrashBefore = "T4" };

        var crash = async () => await rig.Rig.Stepper(crashing).AdvanceAsync(cursor, new TestSegment(), Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>("the process stopped after the child ended and before the call's result was recorded");
        var child = (await rig.Rig.TreeAsync(cursor))[1];
        child.Status.Should().Be(RunStatus.Completed);

        var segment = new TestSegment("instance-2");
        Completion((await rig.Rig.RunAsync(cursor, segment)).Last()).Output.Should().Be("Done.");

        (await rig.Rig.TreeAsync(cursor)).Should().HaveCount(2, "the replayed step found the child it started");
        rig.Rig.ModelCalls.Should().Be(3, "the child's step was not run again");
        var call = (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Attempts).Should().Be((ToolCallState.Completed, 2), "the call ran again, as a started call does, and found its child");
        segment.Of<DelegationCompletedEvent>().Should().ContainSingle(e => e.ChildRun == child.Id);
        segment.Of<DelegationStartedEvent>().Should().BeEmpty("the child had begun already");
    }

    [Fact]
    public async Task An_approval_inside_the_child_parks_both_and_resumes_both()
    {
        await using var rig = await TeamAsync(
            [Delegate("d1"), ScriptedSteps.ToolCall("issue_refund", new { number = "42" }, "r1"), ScriptedSteps.Answer("Refunded."), ScriptedSteps.Answer("It is refunded.")],
            a => a.DelegateTo("researcher", "Finds sources and refunds."),
            researcher: a => a.RequireApproval(r => r.ForTool("issue_refund").AssignTo("group:support-leads")));
        var cursor = await rig.Rig.StartAsync();

        var parked = (await rig.Rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Wait>().Subject;
        var child = (await rig.Rig.TreeAsync(cursor))[1];
        var request = parked.Requests.Should().ContainSingle().Subject;
        (request.Run, request.Step, request.CallId, request.Tool, request.Kind).Should().Be(((RunId?)child.Id, 0, "r1", "issue_refund", PendingRequestKind.Approval),
            "the child's request is the parent's, with its lineage");
        request.RequestId.Should().StartWith(child.Id + "/");
        parked.Resume.Should().Be(cursor, "the parent's step waits");
        rig.IssueRefund.Calls.Should().BeEmpty();
        (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single().State.Should().NotBe(ToolCallState.Completed, "the delegation has no result while the child waits");

        var approval = new RequestAnswer(request.RequestId, ApprovalOutcome.Approve("lead-1"), null, "lead-1", rig.Rig.Host.Time.GetUtcNow());
        Completion((await rig.Rig.RunAsync(parked.Resume, new TestSegment { Answers = [approval] })).Last()).Output.Should().Be("It is refunded.");

        rig.IssueRefund.Calls.Should().ContainSingle();
        (await rig.Rig.RecordAsync(new RunCursor(child.Id, cursor.Tenant, 0, RunCursor.CurrentFormatVersion))).Status.Should().Be(RunStatus.Completed);
        (await rig.Rig.TreeAsync(cursor)).Should().HaveCount(2);
        rig.Rig.ModelCalls.Should().Be(4, "neither step's response was asked for twice");
    }

    [Fact]
    public async Task On_the_in_process_host_a_childs_approval_parks_the_root_and_its_decision_resumes_the_tree()
    {
        await using var rig = await TeamAsync(
            [Delegate("d1"), ScriptedSteps.ToolCall("issue_refund", new { number = "42" }, "r1"), ScriptedSteps.Answer("Refunded."), ScriptedSteps.Answer("It is refunded.")],
            a => a.DelegateTo("researcher", "Finds sources and refunds."),
            researcher: a => a.RequireApproval(r => r.ForTool("issue_refund").AssignTo("user:lead")), runHost: true);
        var handle = await rig.Rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);

        var parked = await rig.Rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        var request = parked.Pending.Should().ContainSingle().Subject;
        var child = (await rig.Rig.TreeAsync(RunCursor.Start(handle.Tenant, handle.Id)))[1];
        request.Run.Should().Be(child.Id);

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);

        (await handle.WaitAsync(Ct)).Output.Should().Be("It is refunded.");
        rig.IssueRefund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_delegates_risk_class_is_derived_from_its_agents_tools_and_its_target_must_be_registered()
    {
        await using var rig = await TeamAsync([], a => a.DelegateTo("researcher", "Finds sources.").DelegateTo(new DelegateBinding { Agent = "billing", Description = "Bills.", Risk = ToolRisk.Destructive }));
        var support = (await rig.Rig.Host.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, rig.Rig.Host.Tenant, Ct))!.Definition;

        support.Tools.Single(t => t.Name == "delegate_to_researcher").Descriptor.Risk.Should().Be(ToolRisk.StateChanging, "researcher's most dangerous tool changes state");
        support.Tools.Single(t => t.Name == "delegate_to_billing").Descriptor.Risk.Should().Be(ToolRisk.Destructive, "a class that is set stands");
        support.Delegates.Select(d => d.Agent).Should().Equal("researcher", "billing");

        var unknown = async () => await Steppers.RigAsync([], a => a.DelegateTo("nobody", "Does nothing."));
        (await unknown.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().Contain(e => e.Code == AgentErrorCodes.AgentTargetUnknown && e.Setting.EndsWith("Delegates[0]", StringComparison.Ordinal));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
