using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.2: screening, the first phase of the tool pipeline (design 06, sections 2 and 3; TOOL-2, SEC-2, HIL-1). Every verdict is
/// reached; the stages run in order and stop at the first that does not allow the call; the verdict and the arguments the call runs with are in
/// the journal before anything executes; and a replayed step reads the verdict and never screens again.</summary>
[Trait("Category", "Component")]
public sealed class ToolPipelineScreeningTests
{
    private static readonly JsonElement OrderSchema = JsonElement.Parse("""{"type":"object","properties":{"number":{"type":"string"}},"required":["number"]}""");

    [Fact]
    public async Task Allow_runs_the_call()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.VerdictReason, call.EffectiveArguments, call.State).Should().Be((StoredVerdict.Allow, (string?)null, (JsonElement?)null, ToolCallState.Completed));
        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task Invalid_arguments_are_denied_with_what_is_wrong_and_the_run_goes_on()
    {
        var find = new FakeTool("lookup", "Looks an order up.", OrderSchema).Returns("found");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("lookup", new { number = 42 }, "c1"), ScriptedSteps.ToolCall("lookup", new { number = "42" }, "c2"), ScriptedSteps.Answer("Found.")],
            a => a.AddTool(find, ToolRisk.ReadOnly), h => h.WithTool(find));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        var first = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (first.Verdict, first.State).Should().Be((StoredVerdict.Deny, ToolCallState.Denied));
        first.VerdictReason.Should().Be("tool.arguments_invalid: The arguments are not valid for the tool 'lookup':\n- '/number' must be string.");
        (await rig.ResultTextAsync(cursor, "c1")).Should().Contain("'/number' must be string", "the model reads what to correct");
        find.Calls.Should().ContainSingle("the tool ran only with the corrected arguments").Which.Arguments["number"]!.ToString().Should().Be("42");
    }

    [Fact]
    public async Task Deny_refuses_the_call_with_its_code()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refused.")]);
        rig.Seams().Guardrails.Add(new StubStage("a guardrail", c => c.Tool == "refund_order" ? new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "Refunds above the limit are blocked.") : ToolVerdict.Allow.Unchanged));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Refund.Calls.Should().BeEmpty();
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().Be("guardrail.blocked: Refunds above the limit are blocked.");
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("guardrail.blocked: Refunds above the limit are blocked.");
    }

    [Fact]
    public async Task A_denial_of_a_tool_marked_to_end_the_run_ends_it()
    {
        var wire = new FakeTool("wire_money", "Wires money.").Returns("wired");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("wire_money", new { amount = 10 }, "c1"), ScriptedSteps.Answer("unused")],
            a => a.AddTool(wire, ToolRisk.Destructive, t => t.ErrorsEndRun = true), h => h.WithTool(wire));
        rig.Seams().Guardrails.Add(new StubStage("a guardrail", _ => new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "Wires are blocked.")));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        var completion = outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion;
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((Runs.RunStatus.Failed, Runs.RunEndReason.ToolFailed, AgentErrorCodes.GuardrailBlocked));
        wire.Calls.Should().BeEmpty();
        rig.ModelCalls.Should().Be(1, "the run ended with the step, and the model was not asked again");
    }

    [Fact]
    public async Task NeedsApproval_makes_the_step_wait_and_nothing_runs()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Single();

        outcome.Should().BeOfType<StepOutcome.Wait>().Which.Requests.Single().RequestId.Should().Be($"{cursor.Run}/0/c2");
        (rig.Find.Calls.Count, rig.Refund.Calls.Count).Should().Be((0, 0), "no call of a response runs while one of them waits");
        var waiting = (await rig.StepAsync(cursor, 0))!.Calls.Single(c => c.CallId == "c2");
        (waiting.Verdict, waiting.VerdictReason, waiting.ApprovalRef).Should().Be((StoredVerdict.Approval, "A call of 'refund_order' needs the approval of group:support-leads.", $"{cursor.Run}/0/c2"));
    }

    [Fact]
    public async Task NeedsInput_fails_closed_until_a_question_can_be_asked()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        rig.Seams().Hooks.Add(new StubStage("ask_user", _ => new ToolVerdict.NeedsInput(new InputRequestSpec("Which order?"))));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        rig.Find.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.VerdictReason).Should().Be((StoredVerdict.Deny, "policy.unavailable: The call of 'find_order' asks the user a question, which this host cannot ask yet; it did not run."));
    }

    [Fact]
    public async Task The_stages_run_in_order_and_stop_at_the_first_that_does_not_allow()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForRisk(ToolRisk.StateChanging).AssignTo("user:ana")));
        var log = new ConcurrentQueue<string>();
        var seams = rig.Seams();
        seams.Hooks.Add(StubStage.Allowing("hook", log));
        seams.Guardrails.Add(StubStage.Allowing("guardrail 1", log));
        seams.Guardrails.Add(new StubStage("guardrail 2", _ => new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "No."), log));
        seams.Guardrails.Add(StubStage.Allowing("guardrail 3", log));
        seams.Approvals.Add(StubStage.Allowing("approval policy", log));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        log.Should().Equal("hook", "guardrail 1", "guardrail 2");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().Verdict.Should().Be(StoredVerdict.Deny, "the guardrail decided before the approval rules were asked");
        seams.Stages().Select(s => s.Name).Should().Equal("the allow-list", "the origin policy", "the tool-call hooks", "hook", "argument validation", "the tool policy",
            "the tool-call guardrails", "guardrail 1", "guardrail 2", "guardrail 3", "the approval policy", "approval policy");
    }

    [Fact]
    public async Task The_verdict_and_the_effective_arguments_are_journalled_before_execution()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42", amount = 500 }, "c1"), ScriptedSteps.Answer("Done.")]);
        var changed = JsonElement.Parse("""{"number":"42","amount":100}""");
        rig.Seams().Guardrails.Add(new StubStage("a guardrail that caps refunds", _ => new ToolVerdict.Allow(changed)));
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T3" };
        var cursor = await rig.StartAsync();
        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();

        await crash.Should().ThrowAsync<SimulatedCrashException>();

        rig.Refund.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.State.Should().Be(ToolCallState.Proposed, "the verdict was written at T1, before anything executed");
        call.Arguments.GetProperty("amount").GetInt32().Should().Be(500, "the model's arguments are kept");
        call.EffectiveArguments!.Value.GetProperty("amount").GetInt32().Should().Be(100);

        await rig.RunAsync(cursor, journal: journal);

        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["amount"]!.ToString().Should().Be("100", "the call runs with the arguments screening left");
    }

    [Fact]
    public async Task A_replay_reuses_the_journalled_verdict()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")]);
        var deny = true;
        var guardrail = new StubStage("a guardrail", c => deny && c.Tool == "refund_order" ? new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked, "No refunds today.") : ToolVerdict.Allow.Unchanged);
        rig.Seams().Guardrails.Add(guardrail);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };
        var cursor = await rig.StartAsync();
        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        deny = false;

        (await rig.RunAsync(cursor, journal: journal)).Last().Should().BeOfType<StepOutcome.Finished>();

        guardrail.Seen.Select(c => (c.Step, c.CallId)).Should().Equal((0, "c1"), (0, "c2"));
        rig.Refund.Calls.Should().BeEmpty("the denial written at T1 stands, though the guardrail would now allow the call");
        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_change_of_arguments_after_validation_is_validated_again()
    {
        var lookup = new FakeTool("lookup", "Looks an order up.", OrderSchema).Returns("found");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("lookup", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(lookup, ToolRisk.ReadOnly), h => h.WithTool(lookup));
        rig.Seams().Guardrails.Add(new StubStage("a broken guardrail", _ => new ToolVerdict.Allow(JsonElement.Parse("""{"number":7}"""))));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        lookup.Calls.Should().BeEmpty();
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().StartWith("tool.arguments_invalid:");
    }

    [Fact]
    public async Task The_tool_policy_denies_a_call_it_does_not_permit()
    {
        // Admission refuses a run whose agent has a tool the policy forbids; the stage holds the rule at each call, here for a run admitted
        // under another policy.
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")], host: h => h.WithOptions(o => o.Tools.MaxRisk = ToolRisk.StateChanging));
        var agent = rig.Host.Services.GetRequiredService<IAgentCatalog>().Registered.Single(a => a.Definition.Name == "support").Definition;
        var run = new RunRecord
        {
            Tenant = rig.Host.Tenant,
            Id = RunId.New(rig.Host.Time),
            RootRun = RunId.New(rig.Host.Time),
            Session = SessionId.New(rig.Host.Time),
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            StatusAt = rig.Host.Time.GetUtcNow(),
            CreatedAt = rig.Host.Time.GetUtcNow(),
        };
        ToolScreeningCall Call(string tool) => new()
        {
            Run = run,
            Agent = agent,
            Step = 0,
            CallId = "c1",
            Tool = tool,
            Binding = agent.Tools.Single(t => t.Name == tool),
            ModelArguments = JsonElement.Parse("{}"),
            Arguments = JsonElement.Parse("{}"),
            Services = rig.Host.Services,
        };

        (await ToolPolicyStage.Instance.ScreenAsync(Call("close_account"), Ct)).Should().Be(new ToolVerdict.Deny(AgentErrorCodes.PolicyDenied, "A call of the tool 'close_account' is not permitted."));
        (await ToolPolicyStage.Instance.ScreenAsync(Call("refund_order"), Ct)).Should().Be(ToolVerdict.Allow.Unchanged);
    }
}
