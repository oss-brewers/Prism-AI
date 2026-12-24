using Prism.Agents.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>An audit record in its tenant's chain (design 02, section 4.7; design 09, section 8): each record holds the hash of the one before,
/// so that a change, a removal or an insertion is found by verification. Append-only.</summary>
public sealed record AuditRecord
{
    private readonly IReadOnlyDictionary<string, string> _details = new Dictionary<string, string>();

    /// <summary>The tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The record's place in the tenant's chain, from 1, with no gap.</summary>
    public required long Sequence { get; init; }

    /// <summary>The record's identifier.</summary>
    public required string Id { get; init; }

    /// <summary>What kind of actor acted.</summary>
    public required string ActorKind { get; init; }

    /// <summary>The actor.</summary>
    public required string ActorId { get; init; }

    /// <summary>What was done.</summary>
    public required string Action { get; init; }

    /// <summary>What kind of thing it was done to.</summary>
    public required string TargetKind { get; init; }

    /// <summary>What it was done to.</summary>
    public required string TargetId { get; init; }

    /// <summary>How it ended.</summary>
    public required string Outcome { get; init; }

    /// <summary>The run it belongs to.</summary>
    public RunId? Run { get; init; }

    /// <summary>The trace it belongs to.</summary>
    public string? TraceId { get; init; }

    /// <summary>Identifiers, counts and hashes.</summary>
    public IReadOnlyDictionary<string, string> Details { get => _details; init => _details = Frozen.Map(value); }

    /// <summary>When it happened.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>The hash of the record before it, in lower-case hexadecimal; empty for the first.</summary>
    public required string PrevHash { get; init; }

    /// <summary>The record's hash, over the previous hash and its own fields.</summary>
    public required string Hash { get; init; }
}
