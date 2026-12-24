using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Gateway;

namespace Prism.Agents.Contexts;

/// <summary>The built-in context strategies (design 07, section 3; MEM-2): each is an <see cref="IChatReducer"/>, the abstraction a host's own
/// strategy implements too. The runtime applies the agent's strategy to the history alone, before a model call whose estimate passes 80% of the
/// usable window (the context window less the maximum output), and checks what it returned (MEM-3). The strategies that need the window or a
/// model are bound to the run when they are applied.</summary>
public static class ContextStrategies
{
    /// <summary>No strategy: a request that does not fit the window is refused with <c>context.window_exceeded</c>.</summary>
    public static IChatReducer None { get; } = new NoneStrategy();

    /// <summary>Keeps the most recent turns, a turn being a user message and what answered it; built on the framework's sliding window.</summary>
    /// <param name="keepTurns">The turns to keep, at least 1.</param>
    /// <returns>The strategy.</returns>
    public static IChatReducer DropOldest(int keepTurns = 8)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keepTurns, 1);
        return new DropOldestStrategy(keepTurns);
    }

    /// <summary>Replaces the oldest messages with a summary written by the model named for the purpose, keeping the most recent ones; built on
    /// the framework's summarisation. The summary is a model call through Prism Gateway, under the run's budget, with the feature
    /// <c>agents.summary</c>.</summary>
    /// <param name="model">The model that writes the summary.</param>
    /// <param name="keepRecent">The most recent groups of messages to keep as they are, at least 1; a tool call and its results are one group.</param>
    /// <returns>The strategy.</returns>
    public static IChatReducer Summarize(ModelTarget model, int keepRecent = 4)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(keepRecent, 1);
        return new SummarizeStrategy(model, keepRecent);
    }

    /// <summary>The default: shortens old tool results, then summarises the oldest messages where a model is named for it, then keeps a window of
    /// recent turns, then removes the oldest groups, each step only while the history is above the share of the window; built on the
    /// framework's pipeline, as Prism-RAG composes it.</summary>
    /// <param name="summaryModel">The model that writes summaries; none when null, and the step is skipped.</param>
    /// <returns>The strategy.</returns>
    public static IChatReducer Automatic(ModelTarget? summaryModel = null) => new AutomaticStrategy(summaryModel);

    /// <summary>A short description of a strategy, for the configuration hash and the step's request manifest: the built-in strategy and its
    /// parameters, or a host's strategy's type.</summary>
    /// <param name="strategy">The strategy.</param>
    /// <returns>The description.</returns>
    internal static string Describe(IChatReducer strategy) => strategy switch
    {
        NoneStrategy => "none",
        DropOldestStrategy d => string.Create(CultureInfo.InvariantCulture, $"drop_oldest({d.KeepTurns})"),
        SummarizeStrategy s => string.Create(CultureInfo.InvariantCulture, $"summarize({s.Model},{s.KeepRecent})"),
        AutomaticStrategy a => a.SummaryModel is null ? "automatic" : $"automatic({a.SummaryModel})",
        _ => strategy.GetType().FullName ?? strategy.GetType().Name,
    };
}

/// <summary>What a built-in strategy is bound to when it is applied: the share of the window the history must come within, and the client
/// that writes summaries.</summary>
/// <param name="TokenTarget">The tokens the history should come within.</param>
/// <param name="Summarizer">The client for summaries, for a strategy that names a model; none otherwise.</param>
internal sealed record ContextStrategyBinding(int TokenTarget, IChatClient? Summarizer);

/// <summary>A built-in strategy, which the runtime binds to the run before it applies it.</summary>
internal interface IBoundContextStrategy
{
    /// <summary>The model the strategy writes summaries with; none for a strategy that writes none.</summary>
    ModelTarget? SummaryModel { get; }

    /// <summary>The reducer for one request.</summary>
    /// <param name="binding">What it is bound to.</param>
    /// <returns>The reducer.</returns>
    IChatReducer Bind(ContextStrategyBinding binding);
}

/// <summary>The strategy <c>None</c>: the history as it is.</summary>
internal sealed record NoneStrategy : IChatReducer
{
    public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) => Task.FromResult(messages);
}

/// <summary>The strategy <c>DropOldest</c>.</summary>
internal sealed record DropOldestStrategy(int KeepTurns) : IChatReducer, IBoundContextStrategy
{
    public ModelTarget? SummaryModel => null;

    public IChatReducer Bind(ContextStrategyBinding binding) => FrameworkCompaction.SlidingWindow(KeepTurns);

    public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) =>
        FrameworkCompaction.SlidingWindow(KeepTurns).ReduceAsync(messages, cancellationToken);
}

/// <summary>The strategy <c>Summarize</c>.</summary>
internal sealed record SummarizeStrategy(ModelTarget Model, int KeepRecent) : IChatReducer, IBoundContextStrategy
{
    public ModelTarget? SummaryModel => Model;

    public IChatReducer Bind(ContextStrategyBinding binding) =>
        FrameworkCompaction.Summarization(binding.Summarizer ?? throw new InvalidOperationException("The strategy Summarize is bound with a client for its model."),
            binding.TokenTarget, KeepRecent);

    public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The strategy Summarize calls a model through Prism Gateway, and is applied by the runtime, which binds it to the run.");
}

/// <summary>The strategy <c>Automatic</c>.</summary>
internal sealed record AutomaticStrategy(ModelTarget? SummaryModel) : IChatReducer, IBoundContextStrategy
{
    public IChatReducer Bind(ContextStrategyBinding binding) => FrameworkCompaction.Automatic(binding.TokenTarget, binding.Summarizer);

    public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The strategy Automatic works to a share of the model's window, and is applied by the runtime, which binds it to the run.");
}
