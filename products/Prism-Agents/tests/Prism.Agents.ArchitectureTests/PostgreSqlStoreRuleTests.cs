using System.Reflection;
using Prism.Agents.Tenancy;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-3.5: the rule of TEN-3 holds for the PostgreSQL stores too: every store of the package is reached through its interface only, and
/// every method it implements takes the tenant, or a management scope, first.</summary>
[Trait("Category", "Unit")]
public sealed class PostgreSqlStoreRuleTests
{
    private static readonly Assembly Package = SolutionModel.Assemblies.Single(a => a.GetName().Name == "Prism.Agents.Stores.PostgreSql");

    public static TheoryData<Type> Stores()
    {
        var data = new TheoryData<Type>();
        foreach (var type in Package.GetTypes().Where(t => t.IsClass && t.GetInterfaces().Any(i => i.Namespace == "Prism.Agents.Storage")))
        {
            data.Add(type);
        }

        return data;
    }

    [Fact]
    public void The_package_has_a_store_for_every_store_interface()
    {
        var implemented = Stores().Select(t => t.Data).SelectMany(t => t.GetInterfaces()).Where(i => i.Namespace == "Prism.Agents.Storage").Select(i => i.Name);
        implemented.Should().BeEquivalentTo(["IRunStore", "IStepJournal", "ISessionStore", "ITenantStore", "IAuditStore", "IFileStore", "IManagementReader", "IContextItemStore",
            "ITenantDataStore"]);
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void A_store_is_internal_and_takes_the_tenant_first(Type store)
    {
        store.IsPublic.Should().BeFalse($"{store.Name} is reached through its interface, so that no other public type accepts a scope (TEN-14)");
        foreach (var contract in store.GetInterfaces().Where(i => i.Namespace == "Prism.Agents.Storage"))
        {
            var map = store.GetInterfaceMap(contract);
            foreach (var method in map.TargetMethods.Where(m => !m.IsSpecialName))
            {
                var first = method.GetParameters().FirstOrDefault()?.ParameterType;
                (first == typeof(TenantId) || first?.Name == "ManagementScope").Should().BeTrue($"{store.Name}.{method.Name} takes the tenant first");
            }
        }
    }
}
