namespace Prism.Agents.Storage;

/// <summary>The usage and cost of a step's model call, as Prism Gateway reported them (design 05, section 6). A value the gateway did not
/// report is null: unknown, not zero.</summary>
public sealed record StepUsage
{
    /// <summary>No usage known.</summary>
    public static StepUsage Unknown { get; } = new();

    /// <summary>Input tokens.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>Input tokens read from the provider's cache, a part of <see cref="InputTokens"/>.</summary>
    public long? CachedTokens { get; init; }

    /// <summary>Input tokens written to the provider's cache, a part of <see cref="InputTokens"/>.</summary>
    public long? CacheWriteTokens { get; init; }

    /// <summary>Output tokens that were reasoning, a part of <see cref="OutputTokens"/>.</summary>
    public long? ReasoningTokens { get; init; }

    /// <summary>The cost; null when the model has no price.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of the cost.</summary>
    public string? Currency { get; init; }

    /// <summary>The version of the price table the cost was taken from.</summary>
    public string? PriceVersion { get; init; }
}
