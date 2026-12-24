using System.Globalization;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Testing;

/// <summary>Two tenants for isolation tests (design 13, section 4). Their identifiers differ, and carry a suffix of their own so that two
/// fixtures over one database do not meet. The stores of WP-1.3 seed each with data of the same shape.</summary>
public sealed class TwoTenantFixture
{
    /// <summary>Creates the two tenants.</summary>
    /// <param name="prefix">The start of both identifiers; <c>tenant</c> when null.</param>
    public TwoTenantFixture(string? prefix = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8].ToString(CultureInfo.InvariantCulture);
        First = new TenantId($"{prefix ?? "tenant"}-a-{suffix}");
        Second = new TenantId($"{prefix ?? "tenant"}-b-{suffix}");
    }

    /// <summary>The first tenant.</summary>
    public TenantId First { get; }

    /// <summary>The second tenant.</summary>
    public TenantId Second { get; }

    /// <summary>Both tenants, the first first.</summary>
    public IReadOnlyList<TenantId> Tenants => [First, Second];

    /// <summary>The tenant that is not the one given.</summary>
    /// <param name="tenant">One of the two.</param>
    /// <returns>The other.</returns>
    /// <exception cref="ArgumentException">The tenant is neither of the two.</exception>
    public TenantId Other(TenantId tenant) =>
        tenant == First ? Second : tenant == Second ? First : throw new ArgumentException($"'{tenant}' is not a tenant of this fixture.", nameof(tenant));
}
