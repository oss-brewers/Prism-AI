// The multi-agent sample (WP-7.4; design 04, section 10.4): Prism-Agents adds no orchestration engine. A PrismAgent is a framework agent, so
// the framework's own builders take it with no adapter code; each turn of each agent is a governed run, journalled and limited on its own; and
// an AgentWorkflowTree gives the workflow's runs one budget.
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Framework;
using Prism.Agents.Testing;

// Each agent asks for at most 20,000 tokens a turn; the workflow's tree grants what it has left, so two at once fit in its 50,000.
await using var host = await AgentTestHost.Create()
    .WithModel("triage", ScriptedSteps.Answer("Order 42 is late: the carrier has not scanned it for three days."),
        ScriptedSteps.Answer("Billing: a refund of the shipping fee is due."))
    .WithModel("research", ScriptedSteps.Answer("The carrier reports the parcel lost in transit."),
        ScriptedSteps.Answer("Research: the carrier confirms the loss."))
    .WithAgent("support", a => a.WithInstructions("You answer customers about their orders.").UseModel("scripted/triage")
        .WithLimits(l => l with { MaxTokens = 20_000 }))
    .WithAgent("researcher", a => a.WithInstructions("You find what happened to an order.").UseModel("scripted/research")
        .WithLimits(l => l with { MaxTokens = 20_000 }))
    .BuildAsync();

var support = host.Services.GetRequiredKeyedService<AIAgent>("support");
var researcher = host.Services.GetRequiredKeyedService<AIAgent>("researcher");

// One budget for every run of the workflow: each agent reserves from what the workflow has left.
var tree = await AgentWorkflowTree.BeginAsync(host.Services, "order-desk", RunLimits.Default with { MaxTokens = 50_000 });
await using (tree)
{
    using (tree.Enter())
    {
        Console.WriteLine("Sequential: support, then the researcher, each reading what the one before said.");
        foreach (var message in await RunAsync(AgentWorkflowBuilder.BuildSequential(support, researcher)))
        {
            Console.WriteLine($"  {message.AuthorName ?? message.Role.Value}: {message.Text}");
        }

        Console.WriteLine("Concurrent: both at once, their answers gathered.");
        foreach (var message in await RunAsync(AgentWorkflowBuilder.BuildConcurrent([support, researcher])))
        {
            Console.WriteLine($"  {message.AuthorName ?? message.Role.Value}: {message.Text}");
        }
    }
}

return 0;

// Runs a workflow of the framework to its output.
static async Task<List<ChatMessage>> RunAsync(Workflow workflow)
{
    await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") });
    await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
    await foreach (var e in run.WatchStreamAsync())
    {
        switch (e)
        {
            case WorkflowOutputEvent { Data: List<ChatMessage> messages }:
                return messages;
            case WorkflowErrorEvent error:
                throw new InvalidOperationException($"The workflow failed: {error.Data}");
        }
    }

    return [];
}
