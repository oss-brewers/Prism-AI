using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.7: loop detection (design 04, section 6; AGT-15). The run ends with <c>run.loop_detected</c> when its last
/// <c>RepeatedCallLimit</c> calls are one tool with one set of arguments, compared in canonical form; another call starts the count again; and
/// the limit is positive, as the owner decided (STATUS.md, section 4).</summary>
[Trait("Category", "Component")]
public sealed class LoopDetectionTests
{
    [Fact]
    public async Task The_same_call_repeated_ends_the_run_whatever_the_order_of_its_keys()
    {
        await using var rig = await RigAsync([
            Call(new Dictionary<string, object?> { ["number"] = "42", ["detail"] = "full" }),
            Call(new Dictionary<string, object?> { ["detail"] = "full", ["number"] = "42" }),
            Call(new Dictionary<string, object?> { ["number"] = "42", ["detail"] = "full" }),
            ScriptedSteps.Answer("unused"),
        ]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Should().HaveCount(4);
        Completion(outcomes[^1]).Should().Match<Prism.Agents.Hosting.RunCompletion>(c => c.Reason == RunEndReason.LoopDetected && c.Error!.Code == AgentErrorCodes.RunLoopDetected);
        Completion(outcomes[^1]).Error!.Message.Should().Contain("find_order").And.Contain("3 times");
        rig.ModelCalls.Should().Be(3);
    }

    [Fact]
    public async Task Different_arguments_reset_the_count()
    {
        await using var rig = await RigAsync([Find("42"), Find("42"), Find("43"), Find("42"), Find("42"), ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        Completion(outcomes[^1]).Reason.Should().Be(RunEndReason.Completed, "no three calls in a row are the same");
        rig.Find.Calls.Should().HaveCount(5);
    }

    [Fact]
    public async Task Calls_of_one_response_count_in_a_row()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("find_order", new { number = "42" }, "c2"), ("find_order", new { number = "42" }, "c3")),
            ScriptedSteps.Answer("unused"),
        ]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        Completion(outcomes[^1]).Reason.Should().Be(RunEndReason.LoopDetected);
    }

    [Fact]
    public async Task A_loop_is_found_again_after_a_resume_from_the_history()
    {
        await using var rig = await RigAsync([Find("42"), Find("42"), Find("42"), ScriptedSteps.Answer("unused")]);
        var cursor = await rig.StartAsync();
        var first = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var second = await rig.Stepper().AdvanceAsync(((Prism.Agents.Hosting.StepOutcome.Continue)first).Next, new TestSegment(), Ct);
        var third = await rig.Stepper().AdvanceAsync(((Prism.Agents.Hosting.StepOutcome.Continue)second).Next, new TestSegment("instance-2"), Ct);

        var fourth = await rig.Stepper().AdvanceAsync(((Prism.Agents.Hosting.StepOutcome.Continue)third).Next, new TestSegment("instance-3"), Ct);

        Completion(fourth).Reason.Should().Be(RunEndReason.LoopDetected, "the count is read from the session's history, not kept by a process");
    }

    [Fact]
    public void A_limit_below_one_is_refused_when_the_agent_is_built()
    {
        var build = () => new AgentBuilder("looping").WithInstructions("Loop.").UseModel("scripted/helper").WithLimits(l => l with { RepeatedCallLimit = 0 }).Build();

        build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().Contain(e => e.Code == AgentErrorCodes.LimitsInvalid && e.Setting.Contains("RepeatedCallLimit", StringComparison.Ordinal));
    }

    [Fact]
    public void Arguments_are_compared_in_canonical_form()
    {
        var a = new FunctionCallContent("c1", "find", new Dictionary<string, object?> { ["b"] = 1, ["a"] = new Dictionary<string, object?> { ["y"] = 2, ["x"] = 1 } });
        var b = new FunctionCallContent("c2", "find", new Dictionary<string, object?> { ["a"] = new Dictionary<string, object?> { ["x"] = 1, ["y"] = 2 }, ["b"] = 1 });
        var c = new FunctionCallContent("c3", "find", new Dictionary<string, object?> { ["a"] = new Dictionary<string, object?> { ["x"] = 1, ["y"] = 3 }, ["b"] = 1 });

        LoopDetector.Key(a).Should().Be(LoopDetector.Key(b)).And.Be("find\u001f{\"a\":{\"x\":1,\"y\":2},\"b\":1}");
        LoopDetector.Key(c).Should().NotBe(LoopDetector.Key(a));
    }

    private static ScriptedResponse Call(Dictionary<string, object?> arguments) =>
        new() { ToolCalls = [new FunctionCallContent("c-" + Guid.NewGuid().ToString("N")[..6], "find_order", arguments)], FinishReason = ChatFinishReason.ToolCalls };
}
