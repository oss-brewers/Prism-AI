using Microsoft.Agents.AI;

namespace Prism.Agents.Contexts;

/// <summary>Wraps one context provider of an agent (design 07, section 4; CTX-1, SEC-3). When the step's agent asks it for context, it returns
/// what the journal recorded for the provider's cadence, or asks the provider within its time limit and records what it supplied; what it
/// supplied reaches the model as one delimited block of data after the history, never as instructions. It does not pass the agent's per-call
/// notice of what was said to the provider: the provider is told once, when the run has ended (<see cref="StepContextJournal.ForwardRunEndAsync"/>).
/// Any framework provider works through it unchanged.</summary>
internal sealed class JournalledContextProvider(StepContextJournal journal, ContextProviderRegistration registration, string key, int index) : AIContextProvider
{
    /// <summary>The provider's key in the journal.</summary>
    public string Key { get; } = key;

    /// <summary>The provider's place among the agent's.</summary>
    public int Index { get; } = index;

    /// <summary>The provider it wraps.</summary>
    public AIContextProvider Inner { get; } = registration.Provider;

    /// <inheritdoc />
    public override IReadOnlyList<string> StateKeys => Inner.StateKeys;

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null) => base.GetService(serviceType, serviceKey) ?? Inner.GetService(serviceType, serviceKey);

    protected override async ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = await journal.ResolveAsync(Key, registration, context, cancellationToken);
        var original = context.AIContext;
        return block.ToMessage() is { } message
            ? new AIContext { Instructions = original.Instructions, Messages = [.. original.Messages ?? [], message], Tools = original.Tools }
            : original;
    }

    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The journalled provider supplies context through InvokingCoreAsync.");

    protected override ValueTask InvokedCoreAsync(InvokedContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
