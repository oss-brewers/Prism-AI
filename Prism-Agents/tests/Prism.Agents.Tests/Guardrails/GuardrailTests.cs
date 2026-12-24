using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Guardrails;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;

namespace Prism.Agents.Tests.Guardrails;

/// <summary>WP-2.8: guardrails on a run's input, its tool calls and its output (design 06, section 9; SEC-1). Each verdict at each stage; a change
/// is what the model or the caller receives; a block on the input ends the run before any model call; an escalation of a call is a wait for
/// approval; and an output released after its guardrails releases nothing that is later blocked.</summary>
[Trait("Category", "Component")]
public sealed class GuardrailTests
{
    public static TheoryData<string> Verdicts => ["allow", "change", "block", "escalate"];

    [Theory]
    [MemberData(nameof(Verdicts))]
    public async Task An_input_guardrail_gives_each_verdict(string verdict)
    {
        var guardrail = new InputGuardrail("pii", _ => TestGuardrails.Verdict(verdict, JsonSerializer.SerializeToElement("Where is my order [masked]?")));
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped.")], a => a.AddGuardrail(guardrail), runHost: true);

        var start = async () => await rig.Host.Runner.RunAsync(Hosts.Request("Where is my order 4111-1111?"), Ct);

        if (verdict is "block" or "escalate")
        {
            (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.GuardrailBlocked);
            rig.ModelCalls.Should().Be(0, "a block on the input ends the run before any model call");
            (await rig.Host.AuditAsync()).Should().ContainSingle(r => r.Action == AuditActions.GuardrailVerdict && r.TargetId == "pii").Which.Details["stage"].Should().Be("input");
            return;
        }

        var result = await start();
        result.Status.Should().Be(RunStatus.Completed);
        guardrail.Seen.Single().Text.Should().Be("Where is my order 4111-1111?");
        rig.Model.Requests.Single().LastUserText.Should().Be(verdict == "change" ? "Where is my order [masked]?" : "Where is my order 4111-1111?",
            "a change is what the model receives");
        (await rig.Host.AuditAsync()).Count(r => r.Action == AuditActions.GuardrailVerdict).Should().Be(verdict == "change" ? 1 : 0, "an allow is not recorded");
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public async Task A_tool_call_guardrail_gives_each_verdict(string verdict)
    {
        var guardrail = new ToolCallGuardrail("refund-cap", c => c.Tool.Name == "refund_order" ? TestGuardrails.Verdict(verdict, JsonElement.Parse("""{"number":"42","amount":100}""")) : GuardrailVerdict.Allowed);
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42", amount = 900 }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.AddGuardrail(guardrail, escalateTo: r => r.AssignTo("group:refund-desk").ExpiresAfter(TimeSpan.FromHours(2))));
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        guardrail.Seen.Single().Arguments.GetProperty("amount").GetInt32().Should().Be(900);
        switch (verdict)
        {
            case "allow":
                rig.Refund.Calls.Single().Arguments["amount"]!.ToString().Should().Be("900");
                break;
            case "change":
                rig.Refund.Calls.Single().Arguments["amount"]!.ToString().Should().Be("100", "a change is what the tool receives");
                call.EffectiveArguments!.Value.GetProperty("amount").GetInt32().Should().Be(100);
                break;
            case "block":
                rig.Refund.Calls.Should().BeEmpty();
                (call.Verdict, call.VerdictReason).Should().Be((StoredVerdict.Deny, "guardrail.blocked: A guardrail blocked the call of 'refund_order': it mentions a card number"));
                outcomes.Last().Should().BeOfType<StepOutcome.Finished>("a denial is a result, and the run goes on");
                break;
            default:
                var wait = outcomes.Single().Should().BeOfType<StepOutcome.Wait>("Escalate becomes NeedsApproval").Which;
                (call.Verdict, call.Approval!.Rule, call.Approval.Reason).Should().Be((StoredVerdict.Approval, "guardrail:refund-cap", "a person should look at this"));
                wait.Requests.Single().Approval!.Approvers.Assignees.Should().Equal("group:refund-desk");
                wait.Requests.Single().Approval!.Approvers.ExpiresAfter.Should().Be(TimeSpan.FromHours(2));
                rig.Refund.Calls.Should().BeEmpty();
                break;
        }

        (await rig.Host.AuditAsync()).Where(r => r.Action == AuditActions.GuardrailVerdict).Select(r => r.Outcome)
            .Should().HaveCount(verdict == "allow" ? 0 : 1);
    }

    [Fact]
    public async Task A_tool_call_guardrail_that_escalates_with_no_approver_named_has_its_call_denied()
    {
        var guardrail = new ToolCallGuardrail("review", _ => new GuardrailVerdict.Escalate("look"));
        var deploymentInput = new InputGuardrail("deployment-input");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            host: h => h.WithServices(s => new PrismAgentsBuilder(s).AddGuardrail(guardrail).AddGuardrail(deploymentInput)));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().StartWith("guardrail.blocked: A guardrail asked for a person's approval");
        rig.Refund.Calls.Should().BeEmpty();
        deploymentInput.Seen.Should().ContainSingle("a deployment's guardrail judges every agent's runs");
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public async Task An_output_guardrail_gives_each_verdict(string verdict)
    {
        var guardrail = new OutputGuardrail("no-cards", _ => TestGuardrails.Verdict(verdict, JsonSerializer.SerializeToElement("Your card [masked] was refunded.")));
        await using var rig = await RigAsync([ScriptedSteps.Answer("Your card 4111-1111 was refunded.")], a => a.AddGuardrail(guardrail), runHost: true);

        var result = await rig.Host.Runner.RunAsync(Hosts.Request(), Ct);

        guardrail.Seen.Single().Output.Should().Be("Your card 4111-1111 was refunded.");
        var stored = (await result.Events.CollectAsync()).ToList();
        switch (verdict)
        {
            case "allow":
                (result.Status, result.Output).Should().Be((RunStatus.Completed, "Your card 4111-1111 was refunded."));
                stored.OfType<GuardrailVerdictEvent>().Should().BeEmpty();
                break;
            case "change":
                (result.Status, result.Output).Should().Be((RunStatus.Completed, "Your card [masked] was refunded."), "a change is what the caller receives");
                result.Messages.Single().Text.Should().Be("Your card [masked] was refunded.", "the session keeps the changed answer");
                stored.OfType<GuardrailVerdictEvent>().Single().Should().Match<GuardrailVerdictEvent>(e => e.Verdict == "change" && e.Stage == GuardrailStage.Output && e.Guardrail == "no-cards");
                break;
            default:
                (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.GuardrailBlocked, AgentErrorCodes.GuardrailBlocked));
                result.Output.Should().BeNull("the output is withheld from the result");
                result.Messages.Should().BeEmpty();
                stored.OfType<GuardrailVerdictEvent>().Single().Verdict.Should().Be(verdict);
                break;
        }
    }

    [Fact]
    public async Task Guardrails_of_a_stage_run_in_order_a_change_feeds_the_next_and_the_deployments_come_first()
    {
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var deployment = new OutputGuardrail("deployment", c => { order.Enqueue("deployment:" + c.Output); return new GuardrailVerdict.Change(JsonSerializer.SerializeToElement("B"), "first"); });
        var first = new OutputGuardrail("first", c => { order.Enqueue("first:" + c.Output); return new GuardrailVerdict.Change(JsonSerializer.SerializeToElement("C"), "second"); });
        var second = new OutputGuardrail("second", c => { order.Enqueue("second:" + c.Output); return new GuardrailVerdict.Block("stop"); });
        var third = new OutputGuardrail("third", c => { order.Enqueue("third"); return GuardrailVerdict.Allowed; });
        await using var rig = await RigAsync([ScriptedSteps.Answer("A")], a => a.AddGuardrail(first).AddGuardrail(second).AddGuardrail(third),
            h => h.WithServices(s => new PrismAgentsBuilder(s).AddGuardrail(deployment)), runHost: true);

        var result = await rig.Host.Runner.RunAsync(Hosts.Request(), Ct);

        order.Should().Equal("deployment:A", "first:B", "second:C");
        result.Error!.Message.Should().Contain("second").And.Contain("stop");
    }

    [Theory]
    [InlineData(OutputRelease.AfterGuardrails, "block")]
    [InlineData(OutputRelease.AfterGuardrails, "allow")]
    [InlineData(OutputRelease.AfterGuardrails, "change")]
    [InlineData(OutputRelease.Streaming, "block")]
    public async Task An_output_released_after_its_guardrails_releases_nothing_that_is_later_blocked(OutputRelease release, string verdict)
    {
        var guardrail = new OutputGuardrail("no-cards", _ => TestGuardrails.Verdict(verdict, JsonSerializer.SerializeToElement("Refunded to [masked].")));
        await using var rig = await RigAsync([new ScriptedResponse { Text = "Refunded to card 4111-1111-1111.", ChunkSize = 5 }],
            a => a.AddGuardrail(guardrail).ReleaseOutput(release), runHost: true);

        var events = await rig.Host.Runner.RunStreamingAsync(Hosts.Request(), Ct).CollectAsync();

        var text = string.Concat(events.OfType<ContentDeltaEvent>().Select(d => d.Text));
        var ended = events.OfType<RunEndedEvent>().Single();
        switch ((release, verdict))
        {
            case (OutputRelease.AfterGuardrails, "block"):
                text.Should().BeEmpty("nothing that is later blocked is released");
                ended.Status.Should().Be(RunStatus.Failed);
                break;
            case (OutputRelease.AfterGuardrails, "allow"):
                text.Should().Be("Refunded to card 4111-1111-1111.");
                events.FindLastIndex(e => e is ContentDeltaEvent).Should().BeLessThan(events.IndexOf(ended));
                break;
            case (OutputRelease.AfterGuardrails, _):
                text.Should().Be("Refunded to [masked].", "what is released is the answer the guardrail left");
                break;
            default:
                text.Should().Be("Refunded to card 4111-1111-1111.", "by default the deltas stream, and the block arrives after them");
                (ended.Status, ended.Error!.Code).Should().Be((RunStatus.Failed, AgentErrorCodes.GuardrailBlocked));
                events.OfType<GuardrailVerdictEvent>().Should().ContainSingle();
                break;
        }
    }

    [Fact]
    public async Task A_guardrail_set_is_checked_when_the_agent_is_built_and_hashed_into_its_version()
    {
        var build = () => new Prism.Agents.Definition.AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper")
            .AddGuardrail(new InputGuardrail("same")).AddGuardrail(new InputGuardrail("same")).AddGuardrail(new OutputGuardrail(" "))
            .AddGuardrail(new ToolCallGuardrail("cap"), r => r.RequireApprovers(0)).Build();

        var errors = build.Should().Throw<AgentConfigurationException>().Which.Errors.Select(e => e.Setting).ToList();

        errors.Should().Contain(["Guardrails.Input[1]", "Guardrails.Output[0]", "Guardrails.Escalations[cap]"]);
        AgentDescriptor Describe(Action<Prism.Agents.Definition.AgentBuilder> configure)
        {
            var builder = new Prism.Agents.Definition.AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper");
            configure(builder);
            return Prism.Agents.Definition.AgentConfigurationHasher.Describe(builder.Build());
        }

        var plain = Describe(_ => { });
        var guarded = Describe(b => b.AddGuardrail(new InputGuardrail("pii")));
        var released = Describe(b => b.AddGuardrail(new InputGuardrail("pii")).ReleaseOutput(OutputRelease.AfterGuardrails));
        new[] { plain.ConfigHash, guarded.ConfigHash, released.ConfigHash }.Should().OnlyHaveUniqueItems();
        Describe(b => b.AddGuardrail(new InputGuardrail("pii"))).ConfigHash.Should().Be(guarded.ConfigHash, "the guardrail is code; its identifier is hashed");
    }
}
