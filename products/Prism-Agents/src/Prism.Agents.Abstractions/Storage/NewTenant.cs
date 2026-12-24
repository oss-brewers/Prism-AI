namespace Prism.Agents.Storage;

/// <summary>The values of a tenant when it is created (design 02, section 4.1).</summary>
public sealed record NewTenant
{
    /// <summary>A name to show.</summary>
    public string? DisplayName { get; init; }

    /// <summary>When the tenant is created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
