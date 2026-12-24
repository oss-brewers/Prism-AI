namespace Prism.Agents;

/// <summary>How one context provider of an agent is asked (design 07, section 4; CTX-1): its key in the journal, its cadence, the allowance of
/// tokens for what it supplies, its time limit, and what its failure does.</summary>
public sealed record ContextProviderOptions
{
    /// <summary>The default time limit of a provider: 10 seconds.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The options of a provider registered with none: cadence <see cref="ContextCadence.Run"/>, no allowance of its own, a time limit of
    /// 10 seconds, and <see cref="ContextProviderFailure.FailRun"/>.</summary>
    public static ContextProviderOptions Default { get; } = new();

    /// <summary>The provider's key in the journal: lower-case letters, digits, hyphens, underscores and dots, at most 64 characters. The provider's
    /// type name when null, with a number after it for a second provider of the same type.</summary>
    public string? Key { get; init; }

    /// <summary>When the provider is asked. Default: <see cref="ContextCadence.Run"/>.</summary>
    public ContextCadence Cadence { get; init; } = ContextCadence.Run;

    /// <summary>The most tokens of what the provider supplies: a longer contribution is cut, with a marker that says so. No allowance of its own
    /// when null; what it supplies still counts against the run's budget and the model's window.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>How long the provider may take. Default: 10 seconds.</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>What the provider's failure or timeout does. Default: <see cref="ContextProviderFailure.FailRun"/>.</summary>
    public ContextProviderFailure OnFailure { get; init; } = ContextProviderFailure.FailRun;
}
