using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.5, as units: a selection is a value that narrows; applying it keeps every other option of the step's call and removes the tools
/// that were not chosen; and the retry policy of a tool falls back to its risk class (WP-2.1).</summary>
[Trait("Category", "Unit")]
public sealed class ToolSelectionTests
{
    private static readonly AgentDefinition Agent = Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).AddTool(Definition.Agents.Refund, ToolRisk.Destructive).Build();

    [Fact]
    public void A_selection_is_a_value()
    {
        ToolSelection.Only("a", "b").Should().Be(ToolSelection.Only("a", "b"));
        ToolSelection.Only("a").Should().NotBe(ToolSelection.Only("b"));
        ToolSelection.All.Should().NotBe(ToolSelection.None);
        ToolSelection.None.Should().NotBe(ToolSelection.All);
        ToolSelection.Only("a").GetHashCode().Should().Be(ToolSelection.Only("b").GetHashCode());
        ToolSelection.All.GetHashCode().Should().Be(-1);
        ToolSelection.All.Tools.Should().BeNull();
        ToolSelection.None.Tools.Should().BeEmpty();
        (ToolSelection.All.Offers("x"), ToolSelection.None.Offers("x"), ToolSelection.Only("x").Offers("x")).Should().Be((true, false, true));
        ToolSelection.Only("a").Equals(null).Should().BeFalse();
    }

    [Fact]
    public async Task Applying_a_selection_keeps_the_other_options_and_removes_what_was_not_chosen()
    {
        var set = await SelectAsync(ToolSelection.Only("find_order"));
        var options = new ChatOptions { Instructions = "Be brief.", Temperature = 0.2f, Tools = [.. Agent.Tools.Select(t => (AITool)t.Function)], ToolMode = ChatToolMode.Auto };

        var applied = set.Apply(options)!;

        applied.Should().NotBeSameAs(options);
        applied.Tools!.OfType<AIFunctionDeclaration>().Select(t => t.Name).Should().Equal("find_order");
        (applied.Instructions, applied.Temperature, applied.ToolMode).Should().Be(("Be brief.", 0.2f, ChatToolMode.Auto));
        options.Tools.Should().HaveCount(2, "the agent's own options are not changed");
        set.Apply(null).Should().BeNull();
        var bare = new ChatOptions();
        set.Apply(bare).Should().BeSameAs(bare, "options with no tool have nothing to narrow");
    }

    [Fact]
    public async Task A_selection_of_none_removes_the_tools_and_the_tool_mode()
    {
        var set = await SelectAsync(ToolSelection.None);
        var options = new ChatOptions { Tools = [.. Agent.Tools.Select(t => (AITool)t.Function)], ToolMode = ChatToolMode.RequireAny };

        var applied = set.Apply(options)!;

        (applied.Tools, applied.ToolMode).Should().Be(((IList<AITool>?)null, (ChatToolMode?)null));
        set.Manifest().GetProperty("tools").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_hash_of_the_declarations_changes_with_what_is_offered()
    {
        var all = await SelectAsync(ToolSelection.All);
        var one = await SelectAsync(ToolSelection.Only("find_order"));
        var same = await SelectAsync(ToolSelection.Only("find_order"));

        all.DeclarationsSha256.Should().NotBe(one.DeclarationsSha256);
        one.DeclarationsSha256.Should().Be(same.DeclarationsSha256);
        one.Manifest().TryGetProperty("tool_selector_failed", out _).Should().BeFalse();
    }

    [Fact]
    public void The_retry_policy_falls_back_to_the_risk_class()
    {
        ToolRetryPolicy.For(ToolRisk.ReadOnly).Should().Be(ToolRetryPolicy.ReadOnlyDefault);
        ToolRetryPolicy.For(ToolRisk.StateChanging).Should().Be(ToolRetryPolicy.None);
        ToolRetryPolicy.For(ToolRisk.Destructive).Should().Be(ToolRetryPolicy.None);
        ToolRetryPolicy.ReadOnlyDefault.MaxAttempts.Should().Be(3);
    }

    private static ValueTask<StepToolSet> SelectAsync(ToolSelection selection)
    {
        var run = new RunRecord
        {
            Tenant = new Tenancy.TenantId("acme"),
            Id = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e"),
            RootRun = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e"),
            Session = SessionId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0f"),
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            StatusAt = DateTimeOffset.UnixEpoch,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
        return StepToolSet.SelectAsync(Agent with { ToolSelector = new StubSelector(_ => selection) }, run, 0, [], NullLogger.Instance, TestContext.Current.CancellationToken);
    }
}
