using System.Text.Json;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A session: the ordered history that successive runs share (design 02, section 4.3).</summary>
public sealed record SessionRecord
{
    /// <summary>The session's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The session.</summary>
    public required SessionId Id { get; init; }

    /// <summary>The user whose session it is.</summary>
    public UserId? User { get; init; }

    /// <summary>The agent the session began with.</summary>
    public required string EntryAgent { get; init; }

    /// <summary>The agent that holds the conversation after a handoff.</summary>
    public required string ActiveAgent { get; init; }

    /// <summary>The session as the framework serialises it.</summary>
    public JsonElement? State { get; init; }

    /// <summary>The sequence the next message takes; an append is conditional on it.</summary>
    public long NextSeq { get; init; }

    /// <summary>When the session was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When a message or the state last changed.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>When the session may be purged.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
