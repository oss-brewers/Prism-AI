using System.Collections.Concurrent;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.1: an agent's tools are exactly the ones its definition lists (design 06, section 1; SEC-2). A call to any other name is denied
/// before any other stage of screening sees it, the model is told the tool does not exist, and a function registered in the host but not in
/// the definition cannot be reached.</summary>
[Trait("Category", "Component")]
public sealed class ToolAllowListTests
{
    [Fact]
    public async Task A_call_to_a_tool_outside_the_definitions_set_is_denied_with_the_reason()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("wipe_disk", new { disk = "c" }, "c1"), ScriptedSteps.Answer("I cannot do that.")]);
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>("a denial is a result, and the run goes on");

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.State).Should().Be((ToolVerdict.Deny, ToolCallState.Denied));
        call.VerdictReason.Should().Be("tool.not_available: The tool 'wipe_disk' does not exist.");
    }

    [Fact]
    public async Task The_model_is_told_the_tool_does_not_exist()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("wipe_disk", null, "c1"), ScriptedSteps.Answer("I cannot do that.")]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        // The framework's client answers a call to a function it was not given (design 04, section 5.6); the journal holds the denial.
        (await rig.ResultTextAsync(cursor, "c1")).Should().ContainEquivalentOf("not found").And.Contain("wipe_disk");
        rig.Model.Requests[1].Messages.SelectMany(m => m.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Should().ContainSingle(r => r.CallId == "c1");
    }

    [Fact]
    public async Task A_tool_registered_in_the_host_and_not_in_the_definition_cannot_be_reached()
    {
        var admin = new FakeTool("admin_reset", "Resets everything.").Returns("reset");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("admin_reset", null, "c1"), ScriptedSteps.Answer("No.")], host: h => h.WithTool(admin));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        admin.Calls.Should().BeEmpty("the function exists in the process, and the agent does not have it");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().StartWith(AgentErrorCodes.ToolNotAvailable);
    }

    [Fact]
    public async Task The_allow_list_is_enforced_before_any_other_stage()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("wipe_disk", null, "c1"), ("find_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")]);
        var log = new ConcurrentQueue<string>();
        var hook = StubStage.Allowing("a hook", log);
        rig.Seams().Hooks.Add(hook);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        hook.Seen.Select(c => c.Tool).Should().Equal(["find_order"], "no stage after the allow-list is shown a call of a tool the agent does not have");
        rig.Find.Calls.Should().ContainSingle();
    }
}
