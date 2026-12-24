namespace Prism.Agents.Runs;

/// <summary>The tokens of a run's model calls, summed over its steps (design 04, section 7.3). A count that a call did not report adds
/// nothing, so a total is what is known; <see cref="UnreportedCalls"/> says how many calls reported no tokens.</summary>
public sealed record UsageTotals
{
    /// <summary>No usage.</summary>
    public static UsageTotals None { get; } = new();

    /// <summary>The model calls.</summary>
    public int ModelCalls { get; init; }

    /// <summary>The calls that reported no token counts: their tokens are unknown, not zero.</summary>
    public int UnreportedCalls { get; init; }

    /// <summary>Input tokens.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Input tokens read from the provider's cache, a part of <see cref="InputTokens"/>.</summary>
    public long CachedTokens { get; init; }

    /// <summary>Input tokens written to the provider's cache, a part of <see cref="InputTokens"/>.</summary>
    public long CacheWriteTokens { get; init; }

    /// <summary>Output tokens that were reasoning, a part of <see cref="OutputTokens"/>.</summary>
    public long ReasoningTokens { get; init; }

    /// <summary>Input and output tokens.</summary>
    public long TotalTokens => InputTokens + OutputTokens;
}
