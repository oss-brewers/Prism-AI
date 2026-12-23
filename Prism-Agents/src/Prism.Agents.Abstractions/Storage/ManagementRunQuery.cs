using Prism.Agents.Runs;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>Which runs to list across tenants (design 02, section 3).</summary>
public sealed record ManagementRunQuery
{
    /// <summary>Runs of this tenant only.</summary>
    public TenantId? Tenant { get; init; }

    /// <summary>Runs in this status only.</summary>
    public RunStatus? Status { get; init; }

    /// <summary>Runs of this agent only.</summary>
    public string? Agent { get; init; }

    /// <summary>The most runs in the page, from 1 to 200. Default: 50.</summary>
    public int Limit { get; init; } = 50;

    /// <summary>The cursor of the page.</summary>
    public string? Cursor { get; init; }
}
