using Prism.Agents.Internal;

namespace Prism.Agents.Storage;

/// <summary>An audited fact, before the store gives it its place in the tenant's chain (design 02, section 4.7; SEC-7). It holds identifiers,
/// counts and hashes, never content (SEC-13).</summary>
public sealed record AuditRecordDraft
{
    private readonly IReadOnlyDictionary<string, string> _details = new Dictionary<string, string>();

    /// <summary>What kind of actor acted: <c>user</c>, <c>agent</c>, <c>operator</c> or <c>system</c>.</summary>
    public required string ActorKind { get; init; }

    /// <summary>The actor.</summary>
    public required string ActorId { get; init; }

    /// <summary>What was done, such as <c>tool.call</c>.</summary>
    public required string Action { get; init; }

    /// <summary>What kind of thing it was done to.</summary>
    public required string TargetKind { get; init; }

    /// <summary>What it was done to.</summary>
    public required string TargetId { get; init; }

    /// <summary>How it ended, such as <c>succeeded</c>.</summary>
    public required string Outcome { get; init; }

    /// <summary>The run it belongs to.</summary>
    public RunId? Run { get; init; }

    /// <summary>The trace it belongs to.</summary>
    public string? TraceId { get; init; }

    /// <summary>Identifiers, counts and hashes.</summary>
    public IReadOnlyDictionary<string, string> Details { get => _details; init => _details = Frozen.Map(value); }

    /// <summary>When it happened.</summary>
    public required DateTimeOffset At { get; init; }
}
