using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Tools;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-1.10: the hook types of the abstractions (design 04, section 8). A decision continues by default, changes with an edit or vetoes
/// with a reason; a hook set is equal to another that holds the same instances in the same order with the same time limit; the edits and
/// contexts copy what they are given.</summary>
[Trait("Category", "Unit")]
public sealed class HookTypeTests
{
    [Fact]
    public void A_decision_continues_by_default_changes_with_an_edit_and_vetoes_with_a_reason()
    {
        default(HookDecision<ToolCallEdit>).Kind.Should().Be(HookDecisionKind.Continue);
        HookDecision<ToolCallEdit>.Continue.Should().Be(default(HookDecision<ToolCallEdit>));
        var edit = new ToolCallEdit { Arguments = JsonElement.Parse("""{"n":1}""") };
        var change = HookDecision<ToolCallEdit>.Change(edit);
        (change.Kind, change.Edit, change.Reason).Should().Be((HookDecisionKind.Change, edit, (string?)null));
        var veto = HookDecision<ToolCallEdit>.Veto("Not today.");
        (veto.Kind, veto.Edit, veto.Reason).Should().Be((HookDecisionKind.Veto, (ToolCallEdit?)null, "Not today."));
    }

    [Fact]
    public void A_change_needs_an_edit_and_a_veto_a_reason()
    {
        var change = () => HookDecision<RunEdit>.Change(null!);
        var veto = () => HookDecision<RunEdit>.Veto(" ");

        change.Should().Throw<ArgumentNullException>();
        veto.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_hook_set_is_equal_to_one_with_the_same_hooks_in_the_same_order_and_the_same_time_limit()
    {
        var first = new Hook();
        var second = new Hook();
        var set = new HookSet { Run = [first, second], ModelCalls = [first], ToolCalls = [second] };

        set.Should().Be(new HookSet { Run = [first, second], ModelCalls = [first], ToolCalls = [second] });
        set.GetHashCode().Should().Be(new HookSet { Run = [first, second], ModelCalls = [first], ToolCalls = [second] }.GetHashCode());
        set.Should().NotBe(new HookSet { Run = [second, first], ModelCalls = [first], ToolCalls = [second] }, "the order is the order they run in");
        set.Should().NotBe(set with { ModelCalls = [second] });
        set.Should().NotBe(set with { ToolCalls = [] });
        set.Should().NotBe(set with { Timeout = TimeSpan.FromSeconds(3) });
        (set.IsEmpty, HookSet.None.IsEmpty, HookSet.None.Timeout).Should().Be((false, true, TimeSpan.FromSeconds(10)));
        new HookSet { ModelCalls = [first] }.IsEmpty.Should().BeFalse();
        new HookSet { ToolCalls = [second] }.IsEmpty.Should().BeFalse();
        set.Equals((HookSet?)null).Should().BeFalse();
    }

    [Fact]
    public void An_agent_definition_with_other_hooks_is_another_definition()
    {
        var hook = new Hook();
        var definition = new AgentDefinition { Name = "support", Instructions = "Help.", Model = new Prism.Gateway.ModelTarget.Default(Prism.Gateway.ModelKind.Chat) };

        definition.Hooks.Should().BeSameAs(HookSet.None);
        definition.Should().NotBe(definition with { Hooks = new HookSet { Run = [hook] } });
        (definition with { Hooks = new HookSet { Run = [hook] } }).Should().Be(definition with { Hooks = new HookSet { Run = [hook] } });
    }

    [Fact]
    public void The_edits_and_contexts_keep_copies_of_their_lists()
    {
        var messages = new List<ChatMessage> { new(ChatRole.User, "hello") };
        var edit = new RunEdit { Input = messages };
        var request = new ModelRequestEdit { Messages = messages };
        var context = new ModelCallHookContext { Tenant = new("acme"), Run = RunId.Parse("run-1"), Agent = new AgentDefinition { Name = "a", Instructions = "i", Model = new Prism.Gateway.ModelTarget.Default(Prism.Gateway.ModelKind.Chat) }, Step = 0, Messages = messages, Services = new EmptyServices() };
        messages.Add(new ChatMessage(ChatRole.User, "later"));

        (edit.Input.Count, request.Messages!.Count, context.Messages.Count).Should().Be((1, 1, 1));
        new ModelRequestEdit().Messages.Should().BeNull("no change of the messages is not an empty list");
    }

    private sealed class Hook : IRunHook, IModelCallHook, IToolCallHook
    {
        public ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct) => ValueTask.FromResult(HookDecision<RunEdit>.Continue);

        public ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct) => ValueTask.FromResult(HookDecision<RunOutputEdit>.Continue);

        public ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct) => ValueTask.FromResult(HookDecision<ModelRequestEdit>.Continue);

        public ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ModelResponseEdit>.Continue);

        public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct) => ValueTask.FromResult(HookDecision<ToolCallEdit>.Continue);

        public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ToolResultEdit>.Continue);
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
