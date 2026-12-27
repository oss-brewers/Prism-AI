using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T6.1, runtime: the plans the agent compiler gives for the golden canvases of T5.1, as committed beside them, run in Prism-Agents in
/// place of the hand-written plans of T2 (which stay as the readers' tests). The canvas tests resolve against a catalogue of made-up guardrail
/// names; here each is given the name of one the runtime pack has, and the model target the scripted model, which is all that changes.</summary>
[Trait("Category", "Runtime")]
public sealed class CompiledPlanRuntimeTests
{
    [Theory]
    [InlineData("agent-minimal")]
    [InlineData("agent-support")]
    public async Task A_compiled_golden_plan_runs_and_answers(string name)
    {
        var ct = TestContext.Current.CancellationToken;
        var plan = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases", name + ".plan.json")))!.AsObject();
        plan["model"]!["target"] = "scripted/chat";
        foreach (var guardrail in plan["guardrails"]!.AsArray())
        {
            guardrail!["id"] = "pii.mask";
        }

        var artefact = Plans.Artefact(plan);
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithText("It shipped yesterday."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Where is my order?")] }, ct);

        run.Output.Should().Be("It shipped yesterday.");
        run.Events.OfType<Prism.Agents.Events.RunStartedEvent>().Single().AgentVersion.Should().Be(artefact.Ref.Version);
    }

    [Fact]
    public async Task The_supervisor_team_as_compiled_delegates_to_its_pinned_member()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefacts = Team("team-supervisor");
        var entry = artefacts[0];
        var billing = artefacts.Single(a => a.Ref.Name.StartsWith("support--billing-agent-p", StringComparison.Ordinal));
        await using var host = await AgentTestHost.Create().WithTenant("acme").WithModelGateway(DefaultChat)
            .WithModel("chat", ScriptedResponse.WithToolCall(DelegateBinding.ToolPrefix + billing.Ref.Name, new Dictionary<string, object?> { ["task"] = "Is invoice 7 paid?" }),
                ScriptedResponse.WithText("Invoice 7 is paid."), ScriptedResponse.WithText("Invoice 7 is paid, says billing."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader([.. artefacts]))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = entry.Ref.Name, AgentVersion = entry.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Invoice 7?")] }, ct);

        run.Output.Should().Be("Invoice 7 is paid, says billing.");
        run.ShouldHaveEmitted<Prism.Agents.Events.DelegationCompletedEvent>();
    }

    [Fact]
    public async Task The_handoff_team_as_compiled_hands_the_conversation_to_a_member()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefacts = Team("team-handoff");
        var entry = artefacts[0];
        var target = JsonNode.Parse(entry.Content.Span)!["handoffs"]![0]!["agent"]!.GetValue<string>();
        await using var host = await AgentTestHost.Create().WithTenant("acme").WithModelGateway(DefaultChat)
            .WithModel("chat", ScriptedResponse.WithToolCall("handoff_to_" + target), ScriptedResponse.WithText("Sales here: it costs ten."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader([.. artefacts]))))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = entry.Ref.Name, AgentVersion = entry.Ref.Version, Input = [new ChatMessage(ChatRole.User, "What does it cost?")] }, ct);

        run.Output.Should().Be("Sales here: it costs ten.");
        run.ShouldHaveEmitted<Prism.Agents.Events.HandoffEvent>();
    }

    /// <summary>The workspace's default chat model, which the compiled plans name as <c>default:chat</c>, is the scripted one, priced, since the supervisor team sets a cost budget.</summary>
    private static void DefaultChat(GatewayTestHost.Builder gateway) => gateway.WithSetting("Prism:Gateway:Defaults:Chat", "scripted/chat").WithPrices("scripted/chat", 1m, 2m);

    /// <summary>A team's committed artefacts, unchanged: their versions are the compiler's, and refer to each other.</summary>
    private static List<Artefacts.PublishedArtefact> Team(string name) =>
        [.. JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases", name + ".plan.json")))!.AsArray().Select(p => Plans.Artefact(p!.AsObject()))];
}
