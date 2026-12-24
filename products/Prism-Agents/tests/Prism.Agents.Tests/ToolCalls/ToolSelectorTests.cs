using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;
using Hasher = Prism.Agents.Definition.AgentConfigurationHasher;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.5: a tool set that changes per step (design 06, section 6; TOOL-9). The model is offered the tools the agent's selector
/// chose; a call to a tool that was not offered is denied; a selector narrows and never adds; a replayed step keeps the selection its journal
/// holds and never asks the selector again; and a selector that throws falls back to what the definition says.</summary>
[Trait("Category", "Component")]
public sealed class ToolSelectorTests
{
    [Fact]
    public async Task The_model_is_offered_the_selected_tools_only()
    {
        var selector = new StubSelector(c => ToolSelection.Only("find_order"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")], a => a.WithToolSelector(selector));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        rig.Model.Requests.Should().HaveCount(2);
        rig.Model.Requests.Should().OnlyContain(r => r.Options!.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).SequenceEqual(new[] { "find_order" }));
        selector.Calls.Should().Be(2, "the selector is asked before each step");
        var context = selector.Contexts.First();
        (context.Tenant, context.Run, context.Agent, context.Step).Should().Be((rig.Host.Tenant, cursor.Run, "support", 0));
        context.Tools.Select(t => t.Name).Should().Equal("find_order", "refund_order", "close_account");
        context.Messages.Should().Contain(m => m.Role == ChatRole.User && m.Text == "Where is my order 42?");
        var manifest = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value;
        manifest.GetProperty("tools").EnumerateArray().Select(t => t.GetString()).Should().Equal("find_order");
        manifest.GetProperty("tools_sha256").GetString().Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public async Task A_call_to_a_tool_that_was_not_offered_is_denied()
    {
        var selector = new StubSelector(c => ToolSelection.Only("find_order"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("I may not.")], a => a.WithToolSelector(selector));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Refund.Calls.Should().BeEmpty("the agent has the tool, and the step did not offer it");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.VerdictReason).Should().Be((ToolVerdict.Deny, "tool.not_available: The tool 'refund_order' is not available in this step."));
    }

    [Fact]
    public async Task A_selector_cannot_add_a_tool()
    {
        var selector = new StubSelector(c => ToolSelection.Only("find_order", "launch_rockets"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("launch_rockets", null, "c1"), ScriptedSteps.Answer("No.")], a => a.WithToolSelector(selector));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Model.Requests[0].Options!.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).Should().Equal("find_order");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().Be("tool.not_available: The tool 'launch_rockets' does not exist.");
    }

    [Fact]
    public async Task The_selection_of_a_replayed_step_is_the_journalled_one()
    {
        var offerFind = true;
        var selector = new StubSelector(c => offerFind ? ToolSelection.Only("find_order") : ToolSelection.Only("refund_order"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")], a => a.WithToolSelector(selector));
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };
        var cursor = await rig.StartAsync();
        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        offerFind = false;

        var replay = await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().BeOfType<StepOutcome.Continue>();
        selector.Calls.Should().Be(1, "a replayed step reaches no model, and the selector is not asked again");
        rig.Find.Calls.Should().ContainSingle("the call allowed under the journalled selection runs");
        (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value.GetProperty("tools").EnumerateArray().Select(t => t.GetString()).Should().Equal("find_order");
    }

    [Theory]
    [InlineData(ToolSelectorFailure.OfferNone, new string[0])]
    [InlineData(ToolSelectorFailure.OfferAll, new[] { "find_order", "refund_order", "close_account" })]
    public async Task A_selector_that_throws_fails_closed_to_the_set_the_definition_names(ToolSelectorFailure onFailure, string[] offered)
    {
        var selector = new StubSelector(_ => throw new InvalidOperationException("the index is down"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.WithToolSelector(selector, onFailure));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (rig.Model.Requests[0].Options?.Tools?.OfType<AIFunctionDeclaration>().Select(t => t.Name) ?? []).Should().Equal(offered);
        var step = (await rig.StepAsync(cursor, 0))!;
        step.Response.RequestManifest!.Value.GetProperty("tool_selector_failed").GetBoolean().Should().BeTrue();
        rig.Find.Calls.Should().HaveCount(onFailure == ToolSelectorFailure.OfferAll ? 1 : 0, "a call of a tool that was not offered is denied");
    }

    [Fact]
    public async Task An_agent_without_a_selector_offers_every_tool_and_records_them()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Hello.")]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Model.Requests[0].Options!.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).Should().Equal("find_order", "refund_order", "close_account");
        (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value.GetProperty("tools").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public void A_fallback_that_is_not_one_is_refused_at_build()
    {
        var build = () => Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).WithToolSelector(new StubSelector(_ => ToolSelection.All), (ToolSelectorFailure)7).Build();

        build.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Setting.Should().Be("OnToolSelectorFailure");
    }

    [Fact]
    public void The_selector_is_part_of_the_configuration_hash_only_where_there_is_one()
    {
        var plain = Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).Build();
        var none = Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).WithToolSelector(new StubSelector(_ => ToolSelection.All)).Build();
        var all = Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).WithToolSelector(new StubSelector(_ => ToolSelection.All), ToolSelectorFailure.OfferAll).Build();

        var hashes = new[] { plain, none, all }.Select(Hasher.ComputeHash).ToList();
        hashes.Should().OnlyHaveUniqueItems();
        Hasher.CanonicalForm(plain).TryGetProperty("tool_selection", out _).Should().BeFalse("the hash of an agent without a selector stands");
        Hasher.CanonicalForm(all).GetProperty("tool_selection").GetProperty("on_failure").GetString().Should().Be("OfferAll");
    }
}
