using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hooks;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;

namespace Prism.Agents.Tests.Hooks;

/// <summary>WP-1.10: hooks before and after a run, a model call and a tool call (design 04, section 8; AGT-9). Each hook observes its operation,
/// can change it so that the change is what runs, and can veto it, which ends the run with <c>hook.vetoed</c> and the reason, or, for a tool
/// call, gives the model the reason. Hooks run in registration order before and in reverse after, the deployment's first; a replayed step
/// applies what the journal holds and asks no hook again.</summary>
[Trait("Category", "Component")]
public sealed class HookTests
{
    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Each_hook_observes_its_operation(bool streaming)
    {
        var hook = new ScriptedHook("h");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Order 42 left on Monday.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync("Where is order 42?");

        var outcome = (await rig.RunAsync(cursor, streaming: streaming)).Last();

        outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion.Reason.Should().Be(RunEndReason.Completed);
        hook.Seen.Should().Equal("before-run", "before-model", "after-model", "before-tool", "after-tool", "before-model", "after-model", "after-run");
        hook.LastRun!.Input.Single().Text.Should().Be("Where is order 42?");
        hook.LastModelCall!.Messages.Should().Contain(m => m.Text == "Where is order 42?");
        hook.LastToolCall!.Arguments.GetProperty("number").GetString().Should().Be("42");
        hook.LastToolResult!.Content.GetString().Should().Contain("order 42: shipped on Monday");
        hook.LastResponse!.Text.Should().Be("Order 42 left on Monday.");
        (hook.LastResult!.Status, hook.LastResult.Output).Should().Be((RunStatus.Completed, "Order 42 left on Monday."));
    }

    [Fact]
    public async Task A_before_run_hook_replaces_the_input_and_the_model_receives_it()
    {
        var hook = new ScriptedHook("h") { BeforeRun = c => HookDecision<RunEdit>.Change(new RunEdit { Input = [new ChatMessage(ChatRole.User, "Where is order 43?")] }) };
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 43 left on Tuesday.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync("Where is order 42?");

        await rig.RunAsync(cursor);

        rig.Model.Requests.Single().LastUserText.Should().Be("Where is order 43?");
        (await rig.HistoryAsync(cursor)).First().Text.Should().Be("Where is order 43?", "the changed input is what is stored and every step reads");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task A_before_model_call_hook_replaces_the_messages_and_the_request_manifest_records_it(bool streaming)
    {
        var hook = new ScriptedHook("h")
        {
            BeforeModel = c => HookDecision<ModelRequestEdit>.Change(new ModelRequestEdit { Messages = [.. c.Messages, new ChatMessage(ChatRole.User, "Answer in French.")] }),
        };
        await using var rig = await RigAsync([ScriptedSteps.Answer("Elle est partie lundi.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, streaming: streaming);

        rig.Model.Requests.Single().LastUserText.Should().Be("Answer in French.", "the change is what the model receives");
        var manifest = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value;
        manifest.GetProperty("hooks").EnumerateArray().Select(h => h.GetString()).Should().Equal(nameof(ScriptedHook));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task An_after_model_call_hook_replaces_the_response_and_the_journal_holds_what_it_returned(bool streaming)
    {
        var hook = new ScriptedHook("h") { AfterModel = (_, r) => HookDecision<ModelResponseEdit>.Change(new ModelResponseEdit { Response = HookRigs.Saying(r.Text.Replace("Monday", "Tuesday", StringComparison.Ordinal)) }) };
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday.").WithUsage(30, 7)], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor, streaming: streaming)).Last();

        outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion.Output.Should().Be("Order 42 left on Tuesday.");
        var step = (await rig.StepAsync(cursor, 0))!;
        StepUsageReader.ToResponse(step.Response).Text.Should().Be("Order 42 left on Tuesday.");
        (step.Response.Usage.InputTokens, step.Response.Usage.OutputTokens).Should().Be((30L, 7L), "the call's usage is kept with the response the hook returned");
    }

    [Fact]
    public async Task A_before_tool_call_hook_changes_the_arguments_and_the_tool_runs_with_them()
    {
        var hook = new ScriptedHook("h") { BeforeTool = c => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = JsonElement.Parse("""{"number":"43"}""") }) };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Single().Arguments["number"]!.ToString().Should().Be("43");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.EffectiveArguments!.Value.GetProperty("number").GetString().Should().Be("43", "the change is written with the response, beside the model's arguments");
        call.Arguments.GetProperty("number").GetString().Should().Be("42");
    }

    [Fact]
    public async Task An_after_tool_call_hook_replaces_the_result_the_model_reads()
    {
        var hook = new ScriptedHook("h") { AfterTool = (_, r) => HookDecision<ToolResultEdit>.Change(new ToolResultEdit { Result = JsonSerializer.SerializeToElement("order 42: [redacted]") }) };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("order 42: [redacted]");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().Result!.Value.GetString().Should().Be("order 42: [redacted]", "the journal records what the hook returned");
    }

    [Fact]
    public async Task An_after_run_hook_replaces_the_output()
    {
        var hook = new ScriptedHook("h") { AfterRun = (_, r) => HookDecision<RunOutputEdit>.Change(new RunOutputEdit { Output = r.Output + " Anything else?" }) };
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (await rig.RecordAsync(cursor)).Output.Should().Be("Order 42 left on Monday. Anything else?");
    }

    [Fact]
    public async Task A_before_run_veto_ends_the_run_with_hook_vetoed_and_the_reason()
    {
        var hook = new ScriptedHook("h") { BeforeRun = _ => HookDecision<RunEdit>.Veto("The user is blocked.") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddHooks(hook));
        var run = RunId.New(rig.Host.Time);

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()], Run = run }, Ct).AsTask();

        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.HookVetoed);
        var record = (await rig.Runs.GetAsync(rig.Host.Tenant, run, Ct))!;
        (record.Status, record.EndReason, record.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HookVetoed, AgentErrorCodes.HookVetoed));
        record.Error.Message.Should().Contain("The user is blocked.");
        rig.ModelCalls.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task A_model_call_veto_before_or_after_ends_the_run_with_hook_vetoed_and_records_nothing(bool after)
    {
        var hook = after
            ? new ScriptedHook("h") { AfterModel = (_, _) => HookDecision<ModelResponseEdit>.Veto("The answer names a competitor.") }
            : new ScriptedHook("h") { BeforeModel = _ => HookDecision<ModelRequestEdit>.Veto("The request names a competitor.") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        var completion = outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion;
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HookVetoed, AgentErrorCodes.HookVetoed));
        completion.Error.Message.Should().Contain(after ? "The answer names a competitor." : "The request names a competitor.");
        rig.Model.Calls.Should().Be(after ? 1 : 0, "a veto before the call keeps it from the model");
        (await rig.StepAsync(cursor, 0)).Should().BeNull("a vetoed response is never recorded");
        (await rig.RecordAsync(cursor)).EndReason.Should().Be(RunEndReason.HookVetoed);
    }

    [Fact]
    public async Task A_before_tool_call_veto_denies_the_call_and_the_model_reads_the_reason()
    {
        var hook = new ScriptedHook("h") { BeforeTool = _ => HookDecision<ToolCallEdit>.Veto("Refunds are closed today.") };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("I could not refund it.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>().Which.Completion.Reason.Should().Be(RunEndReason.Completed, "a denial is a result, and the run goes on");

        rig.Refund.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.VerdictReason).Should().Be((StoredVerdict.Deny, "hook.vetoed: Refunds are closed today."));
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("hook.vetoed: Refunds are closed today.");
    }

    [Fact]
    public async Task An_after_tool_call_veto_gives_the_model_the_reason_in_place_of_the_result()
    {
        var hook = new ScriptedHook("h") { AfterTool = (_, _) => HookDecision<ToolResultEdit>.Veto("The result holds a card number.") };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().ContainSingle("the tool ran; its result is withheld");
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("hook.vetoed: The result holds a card number.");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.HookVetoed));
    }

    [Fact]
    public async Task An_after_run_veto_ends_the_run_with_hook_vetoed_and_withholds_the_output()
    {
        var hook = new ScriptedHook("h") { AfterRun = (_, _) => HookDecision<RunOutputEdit>.Veto("The answer promises a refund.") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("You will be refunded.")], a => a.AddHooks(hook));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var record = await rig.RecordAsync(cursor);
        (record.Status, record.EndReason, record.Error!.Code, record.Output).Should().Be((RunStatus.Failed, RunEndReason.HookVetoed, AgentErrorCodes.HookVetoed, (string?)null));
        record.Error.Message.Should().Contain("The answer promises a refund.");
    }

    [Fact]
    public async Task An_after_run_hook_observes_a_run_that_ends_without_an_answer_and_its_decision_is_ignored()
    {
        var hook = new ScriptedHook("h") { AfterRun = (_, _) => HookDecision<RunOutputEdit>.Change(new RunOutputEdit { Output = "rewritten" }) };
        await using var rig = await RigAsync([RunEndReasonTests.Find("1"), RunEndReasonTests.Find("2")], a => a.AddHooks(hook).WithLimits(l => l with { MaxSteps = 1 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        hook.Seen.Should().EndWith("after-run");
        (hook.LastResult!.Status, hook.LastResult.EndReason).Should().Be((RunStatus.Failed, RunEndReason.StepLimit));
        var record = await rig.RecordAsync(cursor);
        (record.EndReason, record.Output).Should().Be((RunEndReason.StepLimit, (string?)null));
    }

    [Fact]
    public async Task Hooks_run_in_registration_order_before_and_in_reverse_after_the_deployments_first()
    {
        var log = new ConcurrentQueue<string>();
        var deployment = new ScriptedHook("d", log);
        var first = new ScriptedHook("a", log);
        var second = new ScriptedHook("b", log);
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.AddHooks(first).AddHooks(second),
            h => h.WithServices(s => s.AddSingleton<IRunHook>(deployment).AddSingleton<IModelCallHook>(deployment).AddSingleton<IToolCallHook>(deployment)));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        log.Should().StartWith(["d:before-run", "a:before-run", "b:before-run", "d:before-model", "a:before-model", "b:before-model", "b:after-model", "a:after-model", "d:after-model",
            "d:before-tool", "a:before-tool", "b:before-tool", "b:after-tool", "a:after-tool", "d:after-tool"]);
        log.Should().EndWith(["b:after-run", "a:after-run", "d:after-run"]);
    }

    [Fact]
    public async Task Each_change_feeds_the_next_hook()
    {
        var first = new ScriptedHook("a") { BeforeTool = c => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = JsonElement.Parse("""{"number":"43"}""") }) };
        var second = new ScriptedHook("b") { BeforeTool = c => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = JsonElement.Parse($$"""{"number":"{{c.Arguments.GetProperty("number").GetString()}}0"}""") }) };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(first).AddHooks(second));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Single().Arguments["number"]!.ToString().Should().Be("430");
    }

    [Fact]
    public async Task The_deployments_hooks_registered_on_the_builder_run_for_every_agent()
    {
        var deployment = new ScriptedHook("d");
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")], host: h => h.WithServices(s => new PrismAgentsBuilder(s).AddHook((IRunHook)deployment).AddHook((IModelCallHook)deployment).AddHook((IToolCallHook)deployment)));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        deployment.Seen.Should().Equal("before-run", "before-model", "after-model", "after-run");
    }

    [Fact]
    public async Task A_replayed_step_applies_the_journalled_change_and_asks_no_hook_again()
    {
        var hook = new ScriptedHook("h") { BeforeTool = c => HookDecision<ToolCallEdit>.Change(new ToolCallEdit { Arguments = JsonElement.Parse("""{"number":"43"}""") }) };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };
        var cursor = await rig.StartAsync();

        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        var asked = hook.Seen.Count;
        var replay = await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().BeOfType<StepOutcome.Continue>();
        hook.Seen.Skip(asked).Should().Equal(["after-tool"], "the model-call hooks and the before-call hook are not asked again; the tool runs, so its after-call hook is");
        rig.Find.Calls.Single().Arguments["number"]!.ToString().Should().Be("43", "the replay applies the change the journal holds");
        rig.Model.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_replayed_step_returns_the_result_an_after_call_hook_left_and_asks_it_no_more()
    {
        var hook = new ScriptedHook("h") { AfterTool = (_, _) => HookDecision<ToolResultEdit>.Change(new ToolResultEdit { Result = JsonSerializer.SerializeToElement("changed") }) };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        await rig.RunAsync(cursor, journal: journal);

        hook.Seen.Count(s => s == "after-tool").Should().Be(1);
        rig.Find.Calls.Should().ContainSingle();
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("changed");
    }
}
