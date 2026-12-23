using Prism.Agents.Tenancy;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: every method of a store interface takes the tenant, or a declared management scope, as its first argument (TEN-3).</summary>
[Trait("Category", "Unit")]
public sealed class TenantArgumentRuleTests
{
    [Fact]
    public void Every_method_of_a_store_interface_takes_a_TenantId_or_a_management_scope_first()
    {
        var types = PublicSurface.Types(SolutionModel.Assemblies).ToList();
        var stores = types.Where(t => t.IsInterface && t.Namespace == "Prism.Agents.Storage").ToList();
        var scope = types.FirstOrDefault(t => t.Name == "ManagementScope");
        Rules.TenantFirst(stores, typeof(TenantId), scope).Should().BeEmpty();
    }
}
