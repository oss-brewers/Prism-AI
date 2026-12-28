namespace Prism.Studio.ArchitectureTests;

/// <summary>The ten reference rules of design 01, section 3, on the solution as it is; each with a companion that feeds the rule an offending
/// project graph and expects it to fail (T0.3).</summary>
public sealed class ReferenceRuleTests
{
    private static readonly ProjectGraph Solution = ProjectGraph.Load();

    private static ProjectGraph Graph(params ProjectNode[] nodes) => new(nodes);

    private static ProjectNode Source(string name, string[]? projects = null, string[]? packages = null) =>
        new(name, $"src/X/{name}/", projects ?? [], packages ?? []);

    [Fact]
    public void The_graph_reads_the_solution()
    {
        Solution.Find("Prism.Studio.Abstractions").Should().NotBeNull();
        Solution.Projects.Should().OnlyContain(p => p.IsSource || p.IsHost);
    }

    [Fact]
    public void Rule_1_holds() => ReferenceRules.Rule1(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_1_fails_on_a_module_that_references_another_module() =>
        ReferenceRules.Rule1(Graph(Source("Prism.Studio.Apps", ["Prism.Studio.Design"]))).Should().ContainSingle();

    [Fact]
    public void Rule_1_allows_a_module_to_reference_another_modules_contracts() =>
        ReferenceRules.Rule1(Graph(Source("Prism.Studio.Apps", ["Prism.Studio.Design.Contracts"]))).Should().BeEmpty();

    [Fact]
    public void Rule_2_holds() => ReferenceRules.Rule2(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_2_fails_on_abstractions_that_reference_the_suite() =>
        ReferenceRules.Rule2(Graph(Source("Prism.Studio.Abstractions", ["Prism.Studio.Canvas"], ["PrismAI.Agents.Abstractions"]))).Should().HaveCount(2);

    [Fact]
    public void Rule_3_holds() => ReferenceRules.Rule3(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_3_fails_on_a_canvas_that_does_io() =>
        ReferenceRules.Rule3(Graph(Source("Prism.Studio.Canvas", ["Prism.Studio.Runtime"], ["Npgsql"]))).Should().HaveCount(2);

    [Fact]
    public void Rule_4_holds() => ReferenceRules.Rule4(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_4_fails_on_a_module_that_references_a_component() =>
        ReferenceRules.Rule4(Graph(Source("Prism.Studio.Catalogue", packages: ["PrismAI.Agents.Abstractions"]))).Should().ContainSingle();

    [Fact]
    public void Rule_11_holds() => ReferenceRules.Rule11(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_11_fails_on_a_source_project_that_references_the_fakes_and_on_fakes_that_reference_more() =>
        ReferenceRules.Rule11(Graph(
            Source("Prism.Studio.Design", projects: ["Prism.Studio.Testing"]),
            Source("Prism.Studio.Testing", projects: ["Prism.Studio.Abstractions", "Prism.Studio.Kernel"], packages: ["Npgsql"]))).Should().HaveCount(3);

    [Fact]
    public void Rule_5_holds() => ReferenceRules.Rule5(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_5_fails_on_another_project_that_references_a_component() =>
        ReferenceRules.Rule5(Graph(Source("Prism.Studio.Server", packages: ["PrismAI.Workflow"]))).Should().ContainSingle();

    [Fact]
    public void Rule_5_allows_the_runtime_pack_and_the_in_process_planes() =>
        ReferenceRules.Rule5(Graph(
            Source("Prism.Studio.Runtime", packages: ["PrismAI.Agents"]),
            Source("Prism.Studio.Planes.InProcess", packages: ["PrismAI.Gateway"]))).Should().BeEmpty();

    [Fact]
    public void Rule_6_holds() => ReferenceRules.Rule6(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_6_fails_on_prism_rag_outside_the_context_packages_and_on_a_project_that_references_them() =>
        ReferenceRules.Rule6(Graph(
            Source("Prism.Studio.Runtime", ["Prism.Studio.Nodes.Context"], ["PrismAI.RAG.Client"]))).Should().HaveCount(2);

    [Fact]
    public void Rule_6_allows_the_host_to_reference_the_context_packages() =>
        ReferenceRules.Rule6(Graph(new ProjectNode("Prism.Studio.Host", "hosts/Prism.Studio.Host/", ["Prism.Studio.Planes.Context"], []))).Should().BeEmpty();

    [Fact]
    public void Rule_6_allows_a_context_packages_own_tests_and_no_other_test_project() =>
        ReferenceRules.Rule6(Graph(
            new ProjectNode("Prism.Studio.Planes.Context.Tests", "tests/Prism.Studio.Planes.Context.Tests/", ["Prism.Studio.Planes.Context"], []),
            new ProjectNode("Prism.Studio.Server.Tests", "tests/Prism.Studio.Server.Tests/", ["Prism.Studio.Planes.Context"], []))).Should().ContainSingle()
            .Which.Should().StartWith("Prism.Studio.Server.Tests");

    [Fact]
    public void Rule_7_holds() => ReferenceRules.Rule7(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_7_fails_on_a_model_provider_package() =>
        ReferenceRules.Rule7(Graph(Source("Prism.Studio.Runtime", packages: ["OpenAI"]), Source("Prism.Studio.Nodes", packages: ["PrismAI.Gateway.Providers.Anthropic"]))).Should().HaveCount(2);

    [Fact]
    public void Rule_8_holds() => ReferenceRules.Rule8(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_8_fails_on_a_runtime_that_references_a_module() =>
        ReferenceRules.Rule8(Graph(Source("Prism.Studio.Runtime", ["Prism.Studio.Publishing.Contracts"]))).Should().ContainSingle();

    [Fact]
    public void Rule_10_holds() => ReferenceRules.Rule10(Solution).Should().BeEmpty();

    [Fact]
    public void Rule_10_fails_on_a_dotnet_project_inside_the_web_folder() =>
        ReferenceRules.Rule10(Graph(new ProjectNode("Prism.Studio.WebShim", "src/Web/shim/", [], []))).Should().ContainSingle();
}
