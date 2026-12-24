# Context and memory

What a model sees at each step is the agent's instructions, the conversation so far, and whatever your code supplies besides. This page is
about the last two: how much of a long conversation is kept (the **context strategy**), what is added before a model call (**context
providers**), and what an agent remembers across conversations (**memory**). The conversation itself is a [session](sessions.md); retrieval
from documents is [knowledge with Prism-RAG](knowledge-with-prism-rag.md).

Everything supplied to a model is written to the run's journal with the step. A step that is replayed after a crash sees the same context,
and `prism-agents trace` can show exactly what a model was sent ([the command-line tool](../operations/cli.md)).

## Context strategies

A long session eventually does not fit the model's window. The context strategy decides what is kept:

| Strategy | What it does |
|---|---|
| `ContextStrategies.Automatic()` | The default. Shortens old tool results first, then summarises the oldest messages if a model is named for it, then keeps a window of recent turns |
| `ContextStrategies.DropOldest(keepTurns)` | Keeps the most recent turns. A turn is a user message and everything that answered it, so a tool call is never kept without its result |
| `ContextStrategies.Summarize(model, keepRecent)` | Replaces the oldest messages with a summary written by the model you name, and keeps the most recent ones as they were. The summary is a model call through Prism Gateway, counted in the run's budget |
| `ContextStrategies.None` | Keeps everything; a request that does not fit is refused with `context.window_exceeded` |

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/ContextAndMemory.cs#strategy -->
```csharp
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    // Keep the last eight turns of a long session; whole turns only, never half a tool call.
    .WithContextStrategy(ContextStrategies.DropOldest(keepTurns: 8)));

agents.AddAgent("advisor", agent => agent
    .WithInstructions("You advise customers over long conversations.")
    .UseModel("anthropic/claude-sonnet-5-5")
    // Summarise older turns with a cheaper model, and keep the last four as they were.
    .WithContextStrategy(ContextStrategies.Summarize(ModelRef.Parse("anthropic/claude-haiku-5-5"), keepRecent: 4)));
```

Any `IChatReducer` of Microsoft.Extensions.AI can be a strategy. A strategy that breaks the history, for example by leaving a tool result
without its call, is replaced by a window of whole turns, and the metric `prism.agents.context.strategy_rejected` counts it.

## Context providers

A context provider is an Agent Framework `AIContextProvider`: it supplies messages, instructions or tools before the model is called. Use one
for what the agent should know about the user or the situation, such as the customer's open orders:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/ContextAndMemory.cs#provider -->
```csharp
// Supplies the customer's open orders before the model is called.
internal sealed class OpenOrdersProvider : AIContextProvider
{
    public override IReadOnlyList<string> StateKeys => [nameof(OpenOrdersProvider)];

    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new AIContext
        {
            Messages = [new ChatMessage(ChatRole.System, "Open orders: 42 (shipped), 43 (packing).")],
        });
}
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/ContextAndMemory.cs#add-provider -->
```csharp
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddContextProvider(new OpenOrdersProvider(), new ContextProviderOptions
    {
        Key = "open-orders",
        Cadence = ContextCadence.Run,
        MaxTokens = 1_000,
        Timeout = TimeSpan.FromSeconds(5),
        OnFailure = ContextProviderFailure.Continue,
    }));
```

| Option | Default |
|---|---|
| `Key` | The provider's type name: its name in the journal and the trace |
| `Cadence` | `ContextCadence.Run`: asked once when the run starts. `Step`: asked before every model call |
| `MaxTokens` | None of its own; a longer contribution is cut, with a marker that says so. What it supplies counts against the run's budget either way |
| `Timeout` | 10 seconds |
| `OnFailure` | `ContextProviderFailure.FailRun`: the run ends with `knowledge.unavailable`. `Continue`: the run goes on without it, and the step's record says so |

For [agents defined in configuration](defining-agents.md#agents-in-configuration), register a provider by name with
`AddNamedContextProvider` and name it under `ContextProviders`.

## Memory

Memory is what an agent keeps across sessions: facts a user told it, preferences, what it learned. A memory provider is a context provider
with a **scope**:

| Scope | What it holds |
|---|---|
| `MemoryScopeLevel.User` | One user's memory with one agent, from any of their sessions. The default |
| `MemoryScopeLevel.Session` | What was said in this session only |
| `MemoryScopeLevel.Agent` | One agent's memory, shared by every user of the tenant |

Derive from `MemoryContextProvider`: it gives you the scope of each call — the tenant, the user, the agent, the session — and you supply and
store memories within it. You must also erase: deleting a user's data or a whole tenant calls every registered memory provider.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/ContextAndMemory.cs#memory -->
```csharp
// A long-term memory of facts a user asked the agent to remember, kept per user and agent.
internal sealed class FactMemory() : MemoryContextProvider(MemoryScopeLevel.User)
{
    private readonly ConcurrentDictionary<string, ConcurrentBag<(MemoryScope Scope, string Fact)>> _facts = new(StringComparer.Ordinal);

    protected override ValueTask<AIContext> ProvideMemoriesAsync(MemoryScope scope, InvokingContext context, CancellationToken cancellationToken)
    {
        var facts = _facts.TryGetValue(scope.Key, out var found) ? found.Select(f => f.Fact).ToList() : [];
        return ValueTask.FromResult(facts.Count == 0
            ? new AIContext()
            : new AIContext { Messages = [new ChatMessage(ChatRole.System, "You remember: " + string.Join(" ", facts))] });
    }

    protected override ValueTask StoreMemoriesAsync(MemoryScope scope, InvokedContext context, CancellationToken cancellationToken)
    {
        foreach (var message in context.RequestMessages.Where(m => m.Role == ChatRole.User && m.Text.StartsWith("Remember: ", StringComparison.Ordinal)))
        {
            _facts.GetOrAdd(scope.Key, _ => []).Add((scope, message.Text["Remember: ".Length..]));
        }

        return ValueTask.CompletedTask;
    }

    // Deleting a user's data, or a tenant, reaches every memory provider.
    public override ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct)
    {
        foreach (var key in _facts.Where(f => f.Value.Any(v => v.Scope.Tenant == tenant && v.Scope.User == user)).Select(f => f.Key).ToList())
        {
            _facts.TryRemove(key, out _);
        }

        return ValueTask.CompletedTask;
    }

    public override ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct)
    {
        foreach (var key in _facts.Where(f => f.Value.Any(v => v.Scope.Tenant == tenant)).Select(f => f.Key).ToList())
        {
            _facts.TryRemove(key, out _);
        }

        return ValueTask.CompletedTask;
    }
}
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/ContextAndMemory.cs#add-memory -->
```csharp
var memory = new FactMemory();
agents.AddMemoryProvider(memory);
agents.AddAgent("assistant", agent => agent
    .WithInstructions("You are a personal assistant.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddMemory(memory));
```

`AddMemoryProvider` registers the provider with the deployment, which is how a deletion reaches it; `AddMemory` gives it to an agent. The
Prism-RAG connection has a ready-made memory over Prism-RAG's memory routes ([knowledge with Prism-RAG](knowledge-with-prism-rag.md#retrieval-tools-and-memory)).
How a user's data is deleted is in [retention and deletion](../security/retention-and-deletion.md).

## See also

- [Sessions](sessions.md): the conversation itself.
- [Knowledge with Prism-RAG](knowledge-with-prism-rag.md): documents as context.
