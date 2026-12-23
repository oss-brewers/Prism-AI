namespace Prism.Agents.Conformance.Isolation;

/// <summary>One layer of tenant isolation, and the tests that prove it (design 09, section 4).</summary>
/// <param name="Number">The layer's number in design 09, section 4.</param>
/// <param name="Name">The layer.</param>
/// <param name="Mechanism">How it isolates.</param>
/// <param name="Requirements">The requirements it meets.</param>
/// <param name="ProvedBy">The test classes that prove it, as <c>project/class</c>; each exists under <c>tests/</c>.</param>
/// <param name="Open">What of the layer is not yet proved, and the work package that proves it; null when nothing is open.</param>
public sealed record IsolationLayer(int Number, string Name, string Mechanism, string Requirements, IReadOnlyList<string> ProvedBy, string? Open = null);

/// <summary>States, for each of the six layers of design 09, section 4, the tests that prove it (WP-3.5). <c>IsolationLayerReportTests</c> checks
/// that every class named exists, so that the report cannot name a test that is gone.</summary>
public static class IsolationLayerReport
{
    /// <summary>The six layers, in order.</summary>
    public static IReadOnlyList<IsolationLayer> Layers { get; } =
    [
        new(1, "Resolution", "No tenant, no run: the runner refuses a request whose tenant does not resolve, and the tenant is fixed for the run", "TEN-2",
            ["Prism.Agents.Tests/RunAdmissionTests", "Prism.Agents.Tests/TenantResolutionTests"]),
        new(2, "Store interfaces", "Every member of a store interface takes the tenant first; only IManagementReader reads across tenants, with a ManagementScope that the authorisation service alone makes",
            "TEN-3, TEN-14",
            ["Prism.Agents.ArchitectureTests/TenantArgumentRuleTests", "Prism.Agents.ArchitectureTests/ManagementScopeTests",
                "Prism.Agents.Conformance.Tests/InMemoryStoreTenancyConformance", "Prism.Agents.IntegrationTests/PostgreSqlStoreTenancyConformance"],
            "The ManagementScope is made by the authorisation service of WP-3.6"),
        new(3, "Process", "Resources that hold a tenant's data or credentials are keyed by the tenant: connections here; settings, clients and MCP connections with their work packages",
            "TEN-7", ["Prism.Agents.IntegrationTests/TenantResourceIsolationTests"],
            "Cached settings (WP-3.3), provider and MCP clients (WP-2.7, WP-5.5) and sandboxes (WP-6.3) join TenantResourceIsolationTests"),
        new(4, "Database session", "The PostgreSQL stores name the tenant in every transaction, with a setting local to it, as the first statement of each batch",
            "TEN-4", ["Prism.Agents.IntegrationTests/PostgreSqlTenancyConformance", "Prism.Agents.IntegrationTests/RowLevelSecurityTests"]),
        new(5, "Row-level security", "Forced row-level security and four policies on every tenant-owned table; a query without a tenant returns no rows",
            "TEN-4", ["Prism.Agents.IntegrationTests/PostgreSqlTenancyConformance", "Prism.Agents.IntegrationTests/TenancyConformanceSelfTests",
                "Prism.Agents.IntegrationTests/SchemaTenantColumnTests"],
            "The run host's tables in prism_workflow are attacked by WP-4.12"),
        new(6, "Database roles", "The runtime role owns nothing, cannot bypass a policy, and cannot change the schema; start-up refuses a role that could",
            "STO-6", ["Prism.Agents.IntegrationTests/DatabaseRoleTests", "Prism.Agents.IntegrationTests/SchemaGuardTests"]),
    ];
}
