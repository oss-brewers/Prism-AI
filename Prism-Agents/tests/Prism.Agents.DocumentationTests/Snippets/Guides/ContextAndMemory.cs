using System.Collections.Concurrent;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Contexts;
using Prism.Agents.Memory;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/context-and-memory.md.
internal static class ContextAndMemory
{
    public static void Strategies(PrismAgentsBuilder agents)
    {
        #region strategy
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
        #endregion
    }

    #region provider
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
    #endregion

    public static void Providers(PrismAgentsBuilder agents)
    {
        #region add-provider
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
        #endregion
    }

    #region memory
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
    #endregion

    public static void Memory(PrismAgentsBuilder agents)
    {
        #region add-memory
        var memory = new FactMemory();
        agents.AddMemoryProvider(memory);
        agents.AddAgent("assistant", agent => agent
            .WithInstructions("You are a personal assistant.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddMemory(memory));
        #endregion
    }
}
