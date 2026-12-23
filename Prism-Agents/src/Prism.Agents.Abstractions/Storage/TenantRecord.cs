using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A tenant (design 02, section 4.1).</summary>
public sealed record TenantRecord
{
    /// <summary>The tenant.</summary>
    public required TenantId Id { get; init; }

    /// <summary>The tenant's status.</summary>
    public TenantStatus Status { get; init; }

    /// <summary>A name to show.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The current version of the tenant's settings; 0 while none was written.</summary>
    public int SettingsVersion { get; init; }

    /// <summary>When the tenant was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the tenant was last suspended.</summary>
    public DateTimeOffset? SuspendedAt { get; init; }
}
