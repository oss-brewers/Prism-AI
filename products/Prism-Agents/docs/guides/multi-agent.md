# Multi-agent work

Agents can work together in three ways, and every agent involved stays governed: its tools, approvals, guardrails, limits and audit apply
as they do when it runs alone.

| Pattern | What happens | Use it when |
|---|---|---|
| [Delegation](#delegation) | An agent calls another as a tool, and reads its answer | A specialist does part of the task and reports back |
| [Handoff](#handoff) | An agent passes the conversation to another, which continues it | The user should now talk to someone else |
| [Workflows of agents](#workflows-of-agents) | Your code arranges agents in a sequence, in parallel, or as nodes of a business workflow | The order of work is known in advance |

All the runs of one piece of work form a **tree** with one budget: a child run reserves its tokens and cost from its root's, and the limits
`MaxDepth` (3) and `MaxAgents` (8) bound how deep and how wide the tree may grow (`run.depth_limit`, `run.agent_limit`).

## Delegation

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/MultiAgent.cs#delegate -->
```csharp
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
```

The calling model sees a tool `delegate_to_researcher`, whose one argument is the task. A call starts the researcher as a child run, through
the tool pipeline like any call, and the child's answer — or its structured output — is the call's result.

| Option | Default |
|---|---|
| `Description` | What the calling model is told the agent does |
| `Risk` | The risk of the most dangerous tool the delegate has, its own delegates included; so approval rules by risk cover delegation too |
| `PassConversation` | `false`: the child sees the task alone, not the caller's conversation |
| `FailureEndsRun` | `false`: if the child fails, the calling model reads why and carries on |
| `MaxResultBytes` | A tool's default limit on what the calling model reads of the child's answer |

A child run is a run of its own: it has its own journal, events and audit records, and names its parent. The caller's events include
`DelegationStartedEvent` and `DelegationCompletedEvent`.

## Handoff

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/MultiAgent.cs#handoff -->
```csharp
agents.AddAgent("frontdesk", agent => agent
    .WithInstructions("You greet customers and hand them to billing or delivery.")
    .UseModel("anthropic/claude-haiku-5-5")
    .HandOffTo("billing", "delivery"));

agents.AddAgent("billing", agent => agent
    .WithDescription("Invoices, refunds and payments.")
    .WithInstructions("You handle invoices, refunds and payments.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .WithHandoffHistory(HandoffHistory.DropOtherAgentsToolCalls));
```

`HandOffTo` gives the model a handoff tool for each target. After a handoff, the next step runs under the target's definition, in the same
run and session: the target continues the conversation with its own instructions, model and tools. The run's events include a
`HandoffEvent`. What the target sees of the tool calls made before it is its `WithHandoffHistory`:

| `HandoffHistory` | The target sees |
|---|---|
| `DropHandoffCalls` | Every call but the handoff calls. The default |
| `KeepAll` | Every call, the handoff calls included |
| `DropOtherAgentsToolCalls` | The other agents' messages as text, without their tool calls and results |

## Workflows of agents

Every agent you add with `AddAgent` is also a Microsoft Agent Framework `AIAgent`, registered under its name. Agent Framework's workflows —
sequential, concurrent, group chat — take them as they are, and each turn is a governed run. `AgentWorkflowTree` puts the whole workflow
under one tree and one budget:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/MultiAgent.cs#workflow -->
```csharp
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
```

Each run of the workflow records the workflow's root as its parent and reserves from its budget; once the budget is spent, the next agent is
refused with the budget's reason. A failure of one agent reaches the workflow as a failed executor with the run's error code. The
[MultiAgent sample](../../samples/MultiAgent) runs a sequential and a concurrent workflow.

### An agent in a business workflow

With the [durable run host](run-hosts.md#the-prism-ai-workflow-host), an agent can be a node of a business workflow you write in Prism AI
Workflow. Each activation starts a governed run in the workflow instance's tenant; the instance waits on the node without holding a lease, a
thread or a connection; and the run's result becomes the node's output, or its failure the node's failure:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/MultiAgent.cs#agent-node -->
```csharp
public sealed record Claim(string Id, string? Review = null);

// A node of a business workflow of Prism AI Workflow that runs the agent "support" as a governed run.
public static AgentNode ReviewNode(WorkflowBuildContext context) =>
    context.AgentNode("review", agent: "support",
        input: (Claim c) => $"Review claim {c.Id}.",
        output: (Claim c, RunResult r) => c with { Review = r.Output });
```

The run keeps everything a run has alone: its own checkpoints, approvals and audit. Prism AI Workflow's approval queue lists the workflow's
own gates and its agents' approvals together.

## Agents in other processes

An agent served by another process or another organisation is reached over the Agent-to-Agent protocol, which is a preview
([A2A preview](a2a-preview.md)).
