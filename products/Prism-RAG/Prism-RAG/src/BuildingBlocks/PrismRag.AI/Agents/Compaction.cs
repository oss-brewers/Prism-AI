using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

#pragma warning disable MAAI001 // For evaluation only, and chosen by design document 04. Here and not in .editorconfig because the mutation tool compiles this file without reading that (D-R1-75).

namespace PrismRag.AI.Agents;

/// <summary>How an agent keeps its messages within its model's context window (design document 04, section 3.4).</summary>
public enum CompactionMode
{
    /// <summary>Tool results reduced, the oldest turns summarised, then a sliding window, then truncation, from 80 % of the window on.</summary>
    Automatic = 0,

    /// <summary>The last <see cref="CompactionSettings.WindowSize"/> turns are kept.</summary>
    Window = 1,

    /// <summary>Nothing is compacted: a request larger than the window fails with <see cref="CompactionSelector.ContextExceededCode"/>.</summary>
    Off = 2,
}

/// <summary>An agent's compaction settings.</summary>
/// <param name="Mode">The strategy.</param>
/// <param name="WindowSize">The turns a <see cref="CompactionMode.Window"/> keeps.</param>
public sealed record CompactionSettings(CompactionMode Mode = CompactionMode.Automatic, int? WindowSize = null)
{
    /// <summary>The settings of a node: a message window when it gives a window size, automatic otherwise, off when asked.</summary>
    public static CompactionSettings From(string? mode, int? windowSize) => mode switch
    {
        "off" => new(CompactionMode.Off),
        "window" or null when windowSize is > 0 => new(CompactionMode.Window, windowSize),
        _ => new(CompactionMode.Automatic),
    };
}

/// <summary>
/// Chooses the compaction strategy of an agent (FR-AGT-056) from its settings and its model's context window (design document 04,
/// section 3.4): a sliding window of the last N turns for an explicit window size; the automatic pipeline triggered at
/// <see cref="AutomaticThreshold"/> of the input budget; or none.
/// </summary>
public static class CompactionSelector
{
    /// <summary>The share of the input budget (the context window less the answer's tokens) at which automatic compaction starts.</summary>
    public const double AutomaticThreshold = 0.8;

    /// <summary>The context window assumed for a model whose listing gives none.</summary>
    public const int DefaultContextWindow = 32_768;

    /// <summary>The code of a request that is larger than the model's context window.</summary>
    public const string ContextExceededCode = "agent.context_exceeded";

    /// <summary>The key the compaction provider keeps its state under, distinct from every other provider's.</summary>
    public const string StateKey = "prism.rag.compaction";

    /// <summary>The tokens the automatic strategy compacts down to, for a window and the tokens kept for the answer.</summary>
    public static int Threshold(int contextWindow, int maxOutputTokens) =>
        (int)(InputBudget(contextWindow, maxOutputTokens) * AutomaticThreshold);

    /// <summary>The tokens the request may take: the window less the tokens kept for the answer, and at least one.</summary>
    public static int InputBudget(int contextWindow, int maxOutputTokens)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(contextWindow, 1);
        return Math.Max(1, contextWindow - Math.Clamp(maxOutputTokens, 0, contextWindow - 1));
    }

    /// <summary>The strategy of the settings, or null when compaction is off.</summary>
    /// <param name="settings">The agent's settings.</param>
    /// <param name="contextWindow">The model's context window in tokens.</param>
    /// <param name="maxOutputTokens">The tokens kept for the answer.</param>
    /// <param name="summariser">The model that summarises the oldest turns; that step is left out when none is given.</param>
    public static CompactionStrategy? Select(CompactionSettings settings, int contextWindow, int maxOutputTokens = 0, IChatClient? summariser = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        switch (settings.Mode)
        {
            case CompactionMode.Off:
                return null;
            case CompactionMode.Window:
                var turns = settings.WindowSize is { } size and > 0 ? size : throw new ArgumentException("A message window keeps at least one turn.", nameof(settings));
                return new SlidingWindowCompactionStrategy(CompactionTriggers.TurnsExceed(turns), turns);
            default:
                var trigger = CompactionTriggers.TokensExceed(Threshold(contextWindow, maxOutputTokens));
                var stages = new List<CompactionStrategy> { new ToolResultCompactionStrategy(trigger) };
                if (summariser is not null)
                {
                    stages.Add(new SummarizationCompactionStrategy(summariser, trigger));
                }

                stages.Add(new SlidingWindowCompactionStrategy(trigger, 1));
                stages.Add(new TruncationCompactionStrategy(trigger, 1));
                return new PipelineCompactionStrategy(stages);
        }
    }

    /// <summary>
    /// The context provider of an agent's settings, or null when compaction is off: what a node uses, so that the
    /// framework's compaction types, which it marks for evaluation, are named in this file only (design document 04, section 14).
    /// </summary>
    public static AIContextProvider? ProviderFor(CompactionSettings settings, int contextWindow, int maxOutputTokens, IChatClient? summariser, ILoggerFactory? loggerFactory = null) =>
        Provider(Select(settings, contextWindow, maxOutputTokens, summariser), loggerFactory);

    /// <summary>The context provider that applies the strategy before each call, or null when compaction is off.</summary>
    public static AIContextProvider? Provider(CompactionStrategy? strategy, ILoggerFactory? loggerFactory = null) =>
        strategy is null ? null : new CompactionProvider(strategy, StateKey, loggerFactory);
}

/// <summary>A request that does not fit the model's context window.</summary>
public sealed class ContextWindowExceededException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ContextWindowExceededException()
        : this("The request does not fit the model's context window.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ContextWindowExceededException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ContextWindowExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The stable code of the failure.</summary>
    public static string Code => CompactionSelector.ContextExceededCode;
}

/// <summary>
/// Refuses a request whose messages take more tokens than the model's input budget, before the provider sees it, so
/// that a run without compaction fails with <see cref="CompactionSelector.ContextExceededCode"/> rather than the
/// provider's own error.
/// </summary>
/// <param name="inner">The model's client.</param>
/// <param name="budget">The tokens a request may take.</param>
/// <param name="count">Counts the tokens of a text.</param>
public sealed class ContextWindowGuard(IChatClient inner, int budget, Func<string, int> count) : DelegatingChatClient(inner)
{
    /// <summary>The tokens a message adds beyond its text: its role and separators.</summary>
    public const int PerMessage = 4;

    /// <summary>The tokens of the messages and the instructions.</summary>
    public int Count(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var total = options?.Instructions is { Length: > 0 } instructions ? count(instructions) + PerMessage : 0;
        foreach (var message in messages)
        {
            total += PerMessage + message.Contents.Sum(content => content switch
            {
                TextContent text => count(text.Text),
                FunctionCallContent call => count(call.Name) + count(System.Text.Json.JsonSerializer.Serialize(call.Arguments)),
                FunctionResultContent result => count(result.Result?.ToString() ?? string.Empty),
                _ => 0,
            });
        }

        return total;
    }

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? [.. messages];
        Check(list, options);
        return base.GetResponseAsync(list, options, cancellationToken);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? [.. messages];
        Check(list, options);
        await foreach (var update in base.GetStreamingResponseAsync(list, options, cancellationToken).ConfigureAwait(false))
        {
            yield return update;
        }
    }

    private void Check(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var used = Count(messages, options);
        if (used > budget)
        {
            throw new ContextWindowExceededException($"The request takes {used} tokens, more than the {budget} the model's context window leaves for it.");
        }
    }
}
