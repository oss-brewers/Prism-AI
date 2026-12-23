using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>One version of a tenant's settings (design 02, section 4.1). Old versions stay, because a run records the version it started under.</summary>
public sealed record TenantSettingsVersion
{
    /// <summary>The tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The version, from 1.</summary>
    public required int Version { get; init; }

    /// <summary>The settings.</summary>
    public required TenantSettings Settings { get; init; }

    /// <summary>Who changed them.</summary>
    public required string ChangedBy { get; init; }

    /// <summary>When.</summary>
    public required DateTimeOffset ChangedAt { get; init; }
}
