namespace Prism.Agents.Storage;

/// <summary>Which tenants to list (design 02, section 3).</summary>
public sealed record TenantQuery
{
    /// <summary>Tenants in this status only.</summary>
    public TenantStatus? Status { get; init; }

    /// <summary>The most tenants in the page, from 1 to 200. Default: 50.</summary>
    public int Limit { get; init; } = 50;

    /// <summary>The cursor of the page.</summary>
    public string? Cursor { get; init; }
}
