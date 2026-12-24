namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: only the types listed as management readers accept a management scope, and none is reachable from the runner (TEN-14).</summary>
[Trait("Category", "Unit")]
public sealed class ManagementScopeTests
{
    // The management readers of design 02, section 3, and design 09, section 4; and the issuer, the one type that makes a scope, which the core's
    // authorisation service derives (WP-3.6).
    private static readonly string[] Readers = ["IManagementReader", "ManagementScopeIssuer"];

    [Fact]
    public void Only_the_management_readers_accept_a_management_scope_and_none_is_reachable_from_the_runner()
    {
        var types = PublicSurface.Types(SolutionModel.Assemblies).ToList();
        var scope = types.FirstOrDefault(t => t.Name == "ManagementScope");
        if (scope is null)
        {
            // ManagementScope arrives with WP-1.3 and WP-3.6; RuleSelfTests shows the rule failing on a violation until then.
            types.Should().NotContain(t => t.Name == "IManagementReader");
            return;
        }

        Rules.ManagementScopeConfined(types, scope, Readers, types.FirstOrDefault(t => t.Name == "IAgentRunner")).Should().BeEmpty();
    }
}
