using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Testing.ApiHost;

namespace PrismRag.Memory.Tests;

/// <summary>The module's database model against its migrations: every table, column, length and index.</summary>
[Trait("Category", "Unit")]
public sealed class MemoryModelTests
{
    [Fact]
    public async Task The_model__matches_its_last_migration()
    {
        await using var context = ModuleContexts.Memory("Host=localhost;Database=never_opened");

        ModuleModel.HasPendingChanges(context).Should().BeFalse("a change of the model needs a migration");
    }
}

/// <summary>The module's routes as the API description has them, and the audit of its changes.</summary>
[Trait("Category", "Component")]
public sealed class MemoryContractTests(MemoryApiHost host) : IClassFixture<MemoryApiHost>
{
    [Fact]
    public void The_routes__are_those_of_the_api_description()
    {
        // Forgetting a user across the tenant's memories came with C6.4.
        ModuleRoutes.Mapped(host.Host, "Memory").Should().HaveCount(14).And.Equal(ModuleRoutes.Described("Memory"));
    }

    [Fact]
    public void Every_change__is_audited_under_a_name_of_its_own()
    {
        ModuleRoutes.Audited(host.Host, "Memory").Should().Equal(
            "CreateMemory: memory.create of ",
            "DeleteMemory: memory.delete of memory",
            "DeleteMemoryItem: memory.item_delete of memory",
            "ForgetMemoryItem: memory.item_forget of memory",
            "UpdateMemory: memory.update of memory",
            "UpdateMemoryItem: memory.item_update of memory");
    }
}
