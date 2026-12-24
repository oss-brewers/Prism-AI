using Microsoft.Agents.AI;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Memory;

/// <summary>Long-term memory as a framework context provider (design 07, section 5; MEM-4, MEM-5): before a model is called it supplies the
/// items of its scope that match the conversation, and after the run it is handed the exchange to store. Its scope is declared, and the runtime
/// gives it the run's scope at that level: the provider never chooses whose memory it reads. It is also an <see cref="IUserDataEraser"/>, so
/// that deleting a user or a tenant reaches what it stored (MEM-6). Prism-Agents ships no store for it: an implementation comes from the
/// Prism-RAG connection or from the host. The runtime journals what it supplies like any other context provider.</summary>
public abstract class MemoryContextProvider : AIContextProvider, IUserDataEraser
{
    /// <summary>A provider of the scope given.</summary>
    /// <param name="level">Whose memory it reads and writes.</param>
    protected MemoryContextProvider(MemoryScopeLevel level = MemoryScopeLevel.User) => Level = level;

    /// <summary>Whose memory the provider reads and writes.</summary>
    public MemoryScopeLevel Level { get; }

    /// <inheritdoc />
    public abstract ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct);

    /// <inheritdoc />
    public abstract ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct);

    /// <summary>Supplies the memories of the scope that match the conversation.</summary>
    /// <param name="scope">The run's scope at the provider's level.</param>
    /// <param name="context">The invocation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What to add to the request.</returns>
    protected abstract ValueTask<AIContext> ProvideMemoriesAsync(MemoryScope scope, InvokingContext context, CancellationToken cancellationToken);

    /// <summary>Stores what the exchange taught, in the scope.</summary>
    /// <param name="scope">The run's scope at the provider's level; its <see cref="MemoryScope.Run"/> keys what is written.</param>
    /// <param name="context">The run's exchange: its input and what it answered.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when it is stored.</returns>
    protected abstract ValueTask StoreMemoriesAsync(MemoryScope scope, InvokedContext context, CancellationToken cancellationToken);

    /// <inheritdoc />
    /// <remarks>Outside a run of Prism-Agents, or at a level that needs a user in a run with none, nothing is supplied.</remarks>
    protected sealed override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ScopeOf(context.Agent) is { } scope ? ProvideMemoriesAsync(scope, context, cancellationToken) : ValueTask.FromResult(new AIContext());
    }

    /// <inheritdoc />
    /// <remarks>Outside a run of Prism-Agents, or at a level that needs a user in a run with none, nothing is stored.</remarks>
    protected sealed override ValueTask StoreAIContextAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ScopeOf(context.Agent) is { } scope ? StoreMemoriesAsync(scope, context, cancellationToken) : ValueTask.CompletedTask;
    }

    private MemoryScope? ScopeOf(AIAgent agent) => MemoryScope.Of(agent)?.At(Level) is { IsComplete: true } scope ? scope : null;
}
