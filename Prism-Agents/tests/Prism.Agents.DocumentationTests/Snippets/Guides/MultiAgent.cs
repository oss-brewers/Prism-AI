using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Framework;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/multi-agent.md.
internal static class MultiAgent
{
    public static void Delegation(PrismAgentsBuilder agents)
    {
        #region delegate
        agents.AddAgent("researcher", agent => agent
            .WithDescription("Finds what happened to an order.")
            .WithInstructions("You find out what happened to an order, and report the facts.")
            .UseModel("anthropic/claude-sonnet-5-5"));

        agents.AddAgent("support", agent => agent
            .WithInstructions("You answer customers. Ask the researcher when you need the facts of an order.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .DelegateTo(new DelegateBinding
            {
                Agent = "researcher",
                Description = "Finds what happened to an order. Give it the order number and the question.",
                PassConversation = false,
                FailureEndsRun = false,
            })
            .WithLimits(l => l with { MaxDepth = 2, MaxAgents = 4 }));
        #endregion
    }

    public static void Handoff(PrismAgentsBuilder agents)
    {
        #region handoff
        agents.AddAgent("frontdesk", agent => agent
            .WithInstructions("You greet customers and hand them to billing or delivery.")
            .UseModel("anthropic/claude-haiku-5-5")
            .HandOffTo("billing", "delivery"));

        agents.AddAgent("billing", agent => agent
            .WithDescription("Invoices, refunds and payments.")
            .WithInstructions("You handle invoices, refunds and payments.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .WithHandoffHistory(HandoffHistory.DropOtherAgentsToolCalls));
        #endregion
    }

    public static async Task WorkflowAsync(IServiceProvider services, CancellationToken ct)
    {
        #region workflow
        // Every agent added with AddAgent is also an Agent Framework AIAgent, keyed by its name.
        var support = services.GetRequiredKeyedService<AIAgent>("support");
        var researcher = services.GetRequiredKeyedService<AIAgent>("researcher");

        // One budget for every run of the workflow.
        await using var tree = await AgentWorkflowTree.BeginAsync(services, "order-desk", RunLimits.Default with { MaxTokens = 50_000 }, ct: ct);
        using (tree.Enter())
        {
            var workflow = AgentWorkflowBuilder.BuildSequential(support, researcher);
            await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") }, cancellationToken: ct);
            await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
            await foreach (var e in run.WatchStreamAsync(ct))
            {
                if (e is WorkflowOutputEvent { Data: List<ChatMessage> messages })
                {
                    messages.ForEach(m => Console.WriteLine($"{m.AuthorName}: {m.Text}"));
                    break;
                }
            }
        }
        #endregion
    }

    #region agent-node
    public sealed record Claim(string Id, string? Review = null);

    // A node of a business workflow of Prism AI Workflow that runs the agent "support" as a governed run.
    public static AgentNode ReviewNode(WorkflowBuildContext context) =>
        context.AgentNode("review", agent: "support",
            input: (Claim c) => $"Review claim {c.Id}.",
            output: (Claim c, RunResult r) => c with { Review = r.Output });
    #endregion
}
