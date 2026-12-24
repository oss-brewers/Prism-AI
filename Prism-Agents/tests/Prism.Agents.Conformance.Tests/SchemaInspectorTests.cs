using Prism.Agents.Conformance.Isolation;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-3.5: what the database half of TCK-TENANCY calls a problem of a table, named so that the failure says which table and why.</summary>
[Trait("Category", "Unit")]
public sealed class SchemaInspectorTests
{
    private static readonly TableShape Guarded = new("runs", true, true, true, true, true, ["DELETE", "INSERT", "SELECT", "UPDATE"]);

    [Fact]
    public void A_guarded_table_and_a_global_table_without_a_tenant_have_no_problem() =>
        SchemaInspector.FindProblems([Guarded, new TableShape("schema_info", false, false, false, false, false, [])], ["schema_info"]).Should().BeEmpty();

    public static TheoryData<TableShape, string> Flawed => new()
    {
        { Guarded with { HasTenantColumn = false, TenantColumnNotNull = false }, "runs: has no tenant_id that is not null" },
        { Guarded with { TenantColumnNotNull = false }, "runs: has no tenant_id that is not null" },
        { Guarded with { TenantFirstInKey = false }, "runs: tenant_id is not the first column of its primary key" },
        { Guarded with { RowSecurityEnabled = false }, "runs: row-level security is not enabled" },
        { Guarded with { RowSecurityForced = false }, "runs: row-level security is not forced" },
        { Guarded with { PolicyCommands = ["INSERT", "SELECT", "UPDATE"] }, "runs: has 3 policies (INSERT, SELECT, UPDATE), not one each for SELECT, INSERT, UPDATE and DELETE" },
        { Guarded with { PolicyCommands = ["ALL"] }, "runs: has 1 policies (ALL), not one each for SELECT, INSERT, UPDATE and DELETE" },
    };

    [Theory]
    [MemberData(nameof(Flawed))]
    public void Each_missing_guard_is_a_problem_that_names_the_table(TableShape table, string problem) =>
        SchemaInspector.FindProblems([table], []).Should().Equal(problem);

    [Fact]
    public void A_global_table_with_a_tenant_column_is_a_problem() =>
        SchemaInspector.FindProblems([Guarded], ["runs"]).Should().Equal("runs: is listed as global, and has a tenant_id column");

    // WP-4.12: a schema whose keys are its records' own and whose rows may belong to no tenant, as Prism AI Workflow's, says so, and is held to the
    // rest: a tenant column, forced row-level security and four policies.
    [Fact]
    public void A_schema_that_relaxes_the_key_and_the_tenants_presence_is_still_held_to_its_column_and_policies()
    {
        var workflow = new TenancySchema("prism_workflow", ["schema_info"]) { TenantLeadsKey = false, TenantRequired = false, CrossTenantScope = "system", CrossTenantScopeWrites = true };
        var shared = Guarded with { Name = "cache", TenantColumnNotNull = false, TenantFirstInKey = false };

        SchemaInspector.FindProblems([shared, new TableShape("schema_info", false, false, false, false, false, [])], workflow).Should().BeEmpty();
        SchemaInspector.FindProblems([shared with { HasTenantColumn = false }], workflow).Should().Equal("cache: has no tenant_id");
        SchemaInspector.FindProblems([shared with { RowSecurityForced = false }], workflow).Should().Equal("cache: row-level security is not forced");
        SchemaInspector.FindProblems([shared], new TenancySchema("prism_agents", [])).Should().Equal(
            "cache: has no tenant_id that is not null", "cache: tenant_id is not the first column of its primary key");
        (new TenancySchema("prism_agents", []) is { TenantLeadsKey: true, TenantRequired: true, CrossTenantScope: "management", CrossTenantScopeWrites: false })
            .Should().BeTrue("prism_agents keeps the rules of design 02, section 5");
    }
}
