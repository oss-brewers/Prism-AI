namespace Prism.Agents;

/// <summary>The settings of tenancy, under <c>Prism:Agents:Tenancy</c> (design 09, sections 1 and 5; design 02, section 10).</summary>
public sealed class TenancyOptions
{
    /// <summary>How the tenant of a call is found. Default: <see cref="TenancyMode.Resolver"/>, the host supplies a resolver.</summary>
    public TenancyMode Mode { get; set; } = TenancyMode.Resolver;

    /// <summary>The tenant of a single-tenant host: letters, digits, hyphens, underscores and dots, at most 128 characters. Default: <c>default</c>.</summary>
    public string DefaultTenant { get; set; } = "default";

    /// <summary>How long a tenant's deletion waits before it starts, during which it can be withdrawn. At least zero. Default: 7 days.</summary>
    public TimeSpan DeletionGrace { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The time from a deletion request within which every store has removed the tenant's data (TEN-8). Longer than
    /// <see cref="DeletionGrace"/>. Default: 30 days.</summary>
    public TimeSpan DeletionDeadline { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How long a tenant's effective settings are cached for one version of them (design 09, section 2; TEN-13). A change of the
    /// settings is a new version, and is seen by the next run at once; the expiry bounds how long a change of the deployment's own values
    /// takes to reach a cached version. Positive. Default: 30 seconds.</summary>
    public TimeSpan SettingsCacheExpiry { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Makes the host single-tenant: every call belongs to one tenant (design 09, section 1).</summary>
    /// <param name="tenant">The tenant; <c>default</c> when null.</param>
    /// <returns>These options.</returns>
    public TenancyOptions SingleTenant(string? tenant = null)
    {
        Mode = TenancyMode.SingleTenant;
        DefaultTenant = tenant ?? "default";
        return this;
    }
}
