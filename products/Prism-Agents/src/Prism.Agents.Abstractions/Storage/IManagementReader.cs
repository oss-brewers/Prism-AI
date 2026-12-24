namespace Prism.Agents.Storage;

/// <summary>The only interface that reads across tenants (design 02, section 3; TEN-14). It takes a <see cref="ManagementScope"/>, which only
/// the authorisation service can make. Declared here; its implementations arrive with WP-3.2 and WP-3.6.</summary>
public interface IManagementReader
{
    /// <summary>Lists runs across tenants.</summary>
    /// <param name="scope">The leave to read across tenants.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<RunRecord>> ListRunsAsync(ManagementScope scope, ManagementRunQuery query, CancellationToken ct);

    /// <summary>Lists tenants.</summary>
    /// <param name="scope">The leave to read across tenants.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<TenantRecord>> ListTenantsAsync(ManagementScope scope, TenantQuery query, CancellationToken ct);
}
