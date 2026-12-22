using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Operations;

/// <summary>What kind of work a usage record measures.</summary>
public enum UsageKind
{
    /// <summary>A chat completion.</summary>
    Chat = 0,

    /// <summary>An embedding call.</summary>
    Embedding = 1,

    /// <summary>A rerank call.</summary>
    Rerank = 2,

    /// <summary>Speech to text.</summary>
    SpeechToText = 3,

    /// <summary>Text to speech.</summary>
    TextToSpeech = 4,

    /// <summary>Document recognition.</summary>
    DocumentOcr = 5,

    /// <summary>A web search.</summary>
    WebSearch = 6,

    /// <summary>A sandbox execution.</summary>
    Sandbox = 7,

    /// <summary>A document uploaded: one a record, its bytes as the units (FR-ADM-006).</summary>
    DocumentUpload = 8,

    /// <summary>A document parsed: its pages as the units (FR-ADM-006).</summary>
    DocumentPages = 9,
}

/// <summary>One metered call. The gateway writes one for every model call and never blocks the call to do it.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record UsageRecord
{
    /// <summary>The workspace the call was made for.</summary>
    public required WorkspaceId Workspace { get; init; }

    /// <summary>What kind of work was done.</summary>
    public required UsageKind Kind { get; init; }

    /// <summary>The provider that did it.</summary>
    public required string Provider { get; init; }

    /// <summary>The provider instance, by name, when the work was a model call.</summary>
    public string? Instance { get; init; }

    /// <summary>The model, when the work was a model call.</summary>
    public string? Model { get; init; }

    /// <summary>When the call finished.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>The user on whose behalf the call was made, when there is one.</summary>
    public UserId? User { get; init; }

    /// <summary>The run the call belongs to, when there is one.</summary>
    public RunId? Run { get; init; }

    /// <summary>The feature that made the call, for example <c>chat</c> or <c>ingestion.enrich</c>.</summary>
    public string? Source { get; init; }

    /// <summary>The resource the call was made for, such as an assistant or a dataset, when there is one.</summary>
    public string? Resource { get; init; }

    /// <summary>Tokens sent.</summary>
    public long InputTokens { get; init; }

    /// <summary>Tokens received.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Tokens served from the provider's cache.</summary>
    public long CachedInputTokens { get; init; }

    /// <summary>Tokens the model spent reasoning, when it reports them.</summary>
    public long ReasoningTokens { get; init; }

    /// <summary>Units other than tokens: seconds of audio, pages, searches.</summary>
    public double Units { get; init; }

    /// <summary>How long the call took.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>How the call ended.</summary>
    public UsageOutcome Outcome { get; init; }
}

/// <summary>How a metered call ended.</summary>
public enum UsageOutcome
{
    /// <summary>It succeeded.</summary>
    Succeeded = 0,

    /// <summary>It failed.</summary>
    Failed = 1,

    /// <summary>The caller cancelled it.</summary>
    Cancelled = 2,

    /// <summary>It failed before its answer began, and a model group tried its next model instead (FR-MOD-013).</summary>
    FailedOver = 3,
}

/// <summary>Receives usage records in batches.</summary>
public interface IUsageSink
{
    /// <summary>Writes a batch of usage records.</summary>
    Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken cancellationToken);
}

/// <summary>How well a dependency is working.</summary>
public enum HealthState
{
    /// <summary>Working.</summary>
    Healthy = 0,

    /// <summary>Working, with a reduced service.</summary>
    Degraded = 1,

    /// <summary>Not working.</summary>
    Unhealthy = 2,
}

/// <summary>What a plugin reports about the health of what it depends on.</summary>
/// <param name="State">How well it is working.</param>
/// <param name="Description">What is wrong, for an operator.</param>
/// <param name="Data">Named values that help to diagnose it.</param>
public sealed record HealthReport(HealthState State, string? Description = null, IReadOnlyDictionary<string, string>? Data = null)
{
    /// <summary>A report that all is well.</summary>
    public static HealthReport Healthy { get; } = new(HealthState.Healthy);

    /// <summary>True unless the dependency is not working at all.</summary>
    public bool IsUsable => State != HealthState.Unhealthy;

    /// <summary>A report of a reduced service.</summary>
    public static HealthReport Degraded(string description) => new(HealthState.Degraded, description);

    /// <summary>A report that the dependency is not working.</summary>
    public static HealthReport Unhealthy(string description) => new(HealthState.Unhealthy, description);
}
