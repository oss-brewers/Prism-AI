using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A stored file (design 02, section 4.8).</summary>
public sealed record FileRecord
{
    /// <summary>The tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The file.</summary>
    public required FileId Id { get; init; }

    /// <summary>The file's name.</summary>
    public required string Name { get; init; }

    /// <summary>The media type.</summary>
    public required string MediaType { get; init; }

    /// <summary>The run it belongs to.</summary>
    public RunId? Run { get; init; }

    /// <summary>The session it belongs to.</summary>
    public SessionId? Session { get; init; }

    /// <summary>Where it came from.</summary>
    public FileOrigin Origin { get; init; }

    /// <summary>Its size in bytes.</summary>
    public required long SizeBytes { get; init; }

    /// <summary>The SHA-256 of its content, in lower-case hexadecimal, verified as it is read.</summary>
    public required string Sha256 { get; init; }

    /// <summary>When it was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it may be purged.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
