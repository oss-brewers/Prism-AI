namespace Prism.Agents.Storage;

/// <summary>The values of a session when it is created (design 02, section 4.3).</summary>
public sealed record NewSession
{
    /// <summary>The user whose session it is.</summary>
    public UserId? User { get; init; }

    /// <summary>The agent the session begins with.</summary>
    public required string EntryAgent { get; init; }

    /// <summary>When the session is created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the session may be purged; kept until deleted when null.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
